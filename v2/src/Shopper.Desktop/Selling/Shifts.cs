using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Shopper.Desktop.Registers;
using Shopper.Desktop.Storage;
using Shopper.Domain;
using Shopper.Domain.Access;
using Shopper.Domain.Refunds;
using Shopper.Domain.Sales;
using Shopper.Domain.Shifts;

namespace Shopper.Desktop.Selling;

public sealed record Shift(Guid Id, DateTimeOffset OpenedAt, long Float, string Status);

/// <summary>A till sells only while a shift is open, so every cedi in the drawer belongs to somebody's count.</summary>
public sealed partial class Shifts(
    RegisterFile register,
    LocalStore store,
    LocalCommands commands,
    Approvals approvals,
    TillClock clock,
    string appVersion
)
{
    public Task<Shift?> CurrentAsync() => store.ReadAsync(Find);

    /// <summary>Read-only X figures. A cashier without reports must count the drawer blind.</summary>
    public Task<ShiftTotals> ReportAsync(Cashier cashier)
    {
        cashier.Require(Permissions.ReadReports, clock.Read().Server);
        return store.ReadAsync(db =>
        {
            var shift = Find(db) ?? throw new RuleException("SHIFT_REQUIRED", "Open a shift before reading its report.");
            return Read(db, shift).Totals;
        });
    }

    /// <summary>What a shift holds, and everyone who rang something up or moved cash in it.</summary>
    private (ShiftTotals Totals, List<ShiftMovement> Movements, List<Guid> People) Read(SqliteConnection db, Shift shift)
    {
        var sales = db.Query(
            $"""
            SELECT payload FROM local_sale WHERE org_id = {register.OrgId} AND device_id = {register.DeviceId}
              AND shift_id = {shift.Id} AND status = 'completed' ORDER BY id
            """,
            r => SaleEvents.Stored(r.GetString(0))
        );
        var refunds = db.Query(
            $"SELECT payload FROM refund WHERE org_id = {register.OrgId} AND device_id = {register.DeviceId} AND shift_id = {shift.Id} ORDER BY id",
            r =>
            {
                using var stored = JsonDocument.Parse(r.GetString(0));
                return RefundEvents.Decode(stored.RootElement).Refund;
            }
        );
        var movements = db.Query(
            $"SELECT kind, amount, reason, actor_id, at FROM shift_movement WHERE org_id = {register.OrgId} AND shift_id = {shift.Id} ORDER BY at, id",
            r => new ShiftMovement(r.GetString(0), r.GetInt64(1), r.Text(2), r.Id(3), r.Time(4))
        );
        var payments = db.Query(
            $"SELECT method, amount FROM account_payment WHERE org_id = {register.OrgId} AND device_id = {register.DeviceId} AND shift_id = {shift.Id}",
            r => (r.GetString(0), r.GetInt64(1))
        );
        var drops = movements.Where(m => m.Kind == ShiftMovement.Drop).Select(m => m.Amount);
        var people = sales
            .Select(s => s.CashierId)
            .Concat(refunds.Select(r => r.CashierId))
            .Concat(movements.Select(m => m.ActorId));
        return (ShiftTotals.From(shift.Float, sales, refunds, drops, payments), movements, [.. people.Distinct()]);
    }

    public Task<Shift> OpenAsync(Cashier cashier, long cash)
    {
        var (device, server) = clock.Read();
        var at = cashier.Require(Permissions.OpenShift, server);
        return commands.RunAsync("shift.open", cashier.Actor(device), db =>
        {
            if (cash < 0 || cash % Money.Pesewa != 0)
                throw new RuleException("AMOUNT_INVALID", "Enter the cash in the drawer, for example 200.00.");
            if (Find(db) is not null)
                throw new RuleException("SHIFT_OPEN", "This till already has an open shift.");
            var shift = new Shift(Guid.CreateVersion7(), at, cash, "open");
            db.Execute(
                $"""
                INSERT INTO shift (id, org_id, device_id, branch_id, store_id, status, opened_at, opened_by,
                  opened_session_id, float)
                VALUES ({shift.Id}, {register.OrgId}, {register.DeviceId}, {register.BranchId}, {register.StoreId},
                  {shift.Status}, {at}, {cashier.UserId}, {cashier.Session.Id}, {cash})
                """
            );
            var payload = new JsonObject
            {
                ["shiftId"] = shift.Id.ToString(),
                ["float"] = cash,
                ["counts"] = null,
            };
            return (shift, new LocalAudit(payload, "shift", shift.Id));
        });
    }

    /// <summary>Written down before the drawer opens without a sale, so its count can be explained.</summary>
    public Task NoSaleAsync(Cashier cashier, string reason)
    {
        reason = reason.Trim();
        if (reason.Length is 0 or > 200)
            throw new RuleException("REASON_REQUIRED", "Say why the drawer is being opened.");
        var (device, server) = clock.Read();
        var at = cashier.Require(Permissions.OpenShift, server);
        return commands.RunAsync("shift.nosale", cashier.Actor(device), db =>
        {
            var shift = RequireOpen(db);
            var id = Guid.CreateVersion7();
            db.Execute(
                $"""
                INSERT INTO shift_movement (id, org_id, shift_id, kind, amount, reason, actor_id, session_id, at)
                VALUES ({id}, {register.OrgId}, {shift.Id}, 'no_sale', 0, {reason}, {cashier.UserId}, {cashier.Session.Id}, {at})
                """
            );
            var payload = new JsonObject { ["movementId"] = id.ToString(), ["reason"] = reason };
            return (0, new LocalAudit(payload, "shift", shift.Id));
        });
    }

    internal Shift RequireOpen(SqliteConnection db) =>
        Find(db) switch
        {
            { Status: "open" } shift => shift,
            null => throw new RuleException("SHIFT_REQUIRED", "Open a shift before you sell."),
            _ => throw new RuleException("SHIFT_COUNTED", "The drawer is already counted. Close that shift first."),
        };

    private Shift? Find(SqliteConnection db) =>
        db.First(
            $"""
            SELECT id, opened_at, float, status FROM shift
            WHERE org_id = {register.OrgId} AND device_id = {register.DeviceId} AND status <> 'closed'
            """,
            r => new Shift(r.Id(0), r.Time(1), r.GetInt64(2), r.GetString(3))
        );
}
