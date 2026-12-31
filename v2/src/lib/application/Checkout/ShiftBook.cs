using System.Text.Json;
using System.Text.Json.Nodes;
using Npgsql;
using Shopper.Application.Access;
using Shopper.Application.Registers;
using Shopper.Domain;
using Shopper.Domain.Access;
using Shopper.Domain.Sales;
using Shopper.Domain.Shifts;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Checkout;

/// <summary>A browser register's shift that is not closed yet.</summary>
/// <param name="Status">Open, or declared once the drawer is counted and a manager has to look.</param>
public sealed record BrowserShift(
    Guid Id,
    string Status,
    DateTimeOffset OpenedAt,
    Guid OpenedBy,
    long Float,
    string? Declaration,
    long? Threshold
)
{
    public bool IsOpen => Status == "open";

    public DrawerCount? Declared =>
        Declaration is null ? null : JsonSerializer.Deserialize(Declaration, DomainJson.Default.DrawerCount);
}

/// <summary>Which shift a browser register's money belongs to, and what that shift adds up to.</summary>
public static class ShiftBook
{
    public const string Sale = "sale";
    public const string Refund = "refund";
    public const string Payment = "payment";

    public static async Task<BrowserShift?> FindAsync(NpgsqlConnection db, RegisterScope register, CancellationToken ct) =>
        await db.FirstAsync(
            $"""
            SELECT id, status, opened_at, opened_by, float, declaration::text, variance_threshold FROM browser_shift
            WHERE org_id = {register.OrgId} AND device_id = {register.DeviceId} AND status <> 'closed'
            """,
            r => new BrowserShift(
                r.GetGuid(0),
                r.GetString(1),
                r.Time(2),
                r.GetGuid(3),
                r.GetInt64(4),
                r.Text(5),
                r.Maybe<long>(6)
            ),
            ct
        );

    /// <summary>
    /// The open shift money taken now goes into. A register's very first shift opens by itself with an empty drawer; after
    /// one has closed, somebody has to open the next, or a forgotten tab would.
    /// </summary>
    internal static async Task<Guid> RequireAsync(CommandScope scope, Cashier cashier, CancellationToken ct)
    {
        await AuthorizeAsync(scope, cashier, Permissions.Sell, ct);
        if (await FindAsync(scope.Db, cashier.Register, ct) is { } shift)
            return shift.IsOpen
                ? shift.Id
                : throw new RuleException("SHIFT_COUNTED", "The drawer is already counted. Close that shift first.");
        var before = await scope.Db.FirstAsync(
            $"SELECT EXISTS (SELECT 1 FROM browser_shift WHERE org_id = {scope.OrgId} AND device_id = {cashier.Register.DeviceId})",
            r => r.GetBoolean(0),
            ct
        );
        if (before || !await HoldsAsync(scope.Db, cashier, cashier.UserId, Permissions.OpenShift, ct))
            throw new RuleException("SHIFT_REQUIRED", "Open a shift before you take money.");
        var id = await InsertAsync(scope, cashier, 0, ct);
        await scope.AuditAsync("shift.open", Opened(id, 0, true), ct);
        return id;
    }

    internal static Task LinkAsync(CommandScope scope, Guid shiftId, string kind, Guid eventId, CancellationToken ct) =>
        scope.Db.ExecuteAsync(
            $"INSERT INTO browser_shift_event (org_id, shift_id, kind, event_id) VALUES ({scope.OrgId}, {shiftId}, {kind}, {eventId})",
            ct
        );

    internal static async Task<Guid> InsertAsync(CommandScope scope, Cashier cashier, long cash, CancellationToken ct)
    {
        var (id, register) = (Guid.CreateVersion7(), cashier.Register);
        await scope.Db.ExecuteAsync(
            $"""
            INSERT INTO browser_shift (id, org_id, device_id, store_id, branch_id, opened_at, opened_by, session_id, float)
            VALUES ({id}, {scope.OrgId}, {register.DeviceId}, {register.StoreId}, {register.BranchId},
              {IsoTime.Truncate(DateTimeOffset.UtcNow)}, {cashier.UserId}, {cashier.SessionId}, {cash})
            """,
            ct
        );
        return id;
    }

    internal static AuditDetails Opened(Guid id, long cash, bool automatic) =>
        About(id, new JsonObject { ["float"] = cash, ["automatic"] = automatic });

    internal static AuditDetails About(Guid id, JsonObject payload)
    {
        payload["shiftId"] = id.ToString();
        return new AuditDetails(payload) { Entity = "shift", EntityId = id };
    }

    /// <summary>The session, its register and the person's role are all read again, not taken from the sign-in.</summary>
    internal static async Task AuthorizeAsync(CommandScope scope, Cashier cashier, string permission, CancellationToken ct)
    {
        var claimed = (cashier.OrgId, cashier.SessionId);
        await CashierSessions.RequireAsync(scope, cashier.Register, claimed, cashier.Proof, permission, null, ct);
        if (!await HoldsAsync(scope.Db, cashier, cashier.UserId, permission, ct))
            throw new RuleException("PERMISSION_DENIED", "This cashier may not do that.");
    }

    internal static Task<bool> HoldsAsync(
        NpgsqlConnection db,
        Cashier cashier,
        Guid userId,
        string permission,
        CancellationToken ct
    ) => Grants.HoldsAsync(db, cashier.OrgId, userId, permission, cashier.Register.BranchId, DateTimeOffset.UtcNow, ct, true);

    public static async Task<ShiftTotals> TotalsAsync(NpgsqlConnection db, Guid orgId, BrowserShift shift, CancellationToken ct)
    {
        var sales = await db.QueryAsync(
            $"""
            SELECT s.payload::text FROM browser_shift_event e JOIN sale s ON s.org_id = e.org_id AND s.id = e.event_id
            WHERE e.org_id = {orgId} AND e.shift_id = {shift.Id} AND e.kind = {Sale} ORDER BY e.event_id
            """,
            r => SaleEvents.Stored(r.GetString(0)),
            ct
        );
        var refunds = await db.QueryAsync(
            $"""
            SELECT f.payload::text FROM browser_shift_event e JOIN refund f ON f.org_id = e.org_id AND f.id = e.event_id
            WHERE e.org_id = {orgId} AND e.shift_id = {shift.Id} AND e.kind = {Refund} ORDER BY e.event_id
            """,
            r => JsonSerializer.Deserialize(r.GetString(0), DomainJson.Default.RefundSnapshot)!,
            ct
        );
        var payments = await db.QueryAsync(
            $"""
            SELECT c.method, -c.amount FROM browser_shift_event e JOIN credit_entry c ON c.org_id = e.org_id AND c.id = e.event_id
            WHERE e.org_id = {orgId} AND e.shift_id = {shift.Id} AND e.kind = {Payment} ORDER BY e.event_id
            """,
            r => (r.GetString(0), r.GetInt64(1)),
            ct
        );
        var drops = (await MovementsAsync(db, orgId, shift.Id, ct)).Where(m => m.Kind == ShiftMove.Drop).Select(m => m.Amount);
        return ShiftTotals.From(shift.Float, sales, refunds, drops, payments);
    }

    public static Task<List<ShiftMovement>> MovementsAsync(NpgsqlConnection db, Guid orgId, Guid shiftId, CancellationToken ct) =>
        db.QueryAsync(
            $"""
            SELECT kind, amount, reason, actor_id, at FROM browser_shift_movement
            WHERE org_id = {orgId} AND shift_id = {shiftId} ORDER BY at, id
            """,
            r => new ShiftMovement(r.GetString(0), r.GetInt64(1), r.Text(2), r.GetGuid(3), r.Time(4)),
            ct
        );
}
