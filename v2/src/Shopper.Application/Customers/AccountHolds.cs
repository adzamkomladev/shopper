using System.Text.Json.Nodes;
using Shopper.Application.Access;
using Shopper.Application.Registers;
using Shopper.Contracts;
using Shopper.Domain;
using Shopper.Domain.Access;
using Shopper.Domain.Customers;
using Shopper.Domain.Sales;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Customers;

/// <summary>
/// Credit or points set aside for one payment, under the customer's row lock, so two registers cannot spend the same
/// cedi. The hold's id is the payment's id. An unspent one stops counting after an hour.
/// </summary>
public sealed class AccountHolds(CommandRunner commands)
{
    public Task<HoldReply> CreateAsync(RegisterScope register, HoldRequest request, string appVersion, CancellationToken ct) =>
        commands.RunAsync(
            "customer.hold.create",
            register.Context(appVersion),
            async scope =>
            {
                var body = request.Hold;
                await AuthorizeAsync(scope, register, (body.OrgId, body.SessionId), request.Proof, ct);
                if (await Hold.FindAsync(scope, body.Id, ct) is { } saved)
                {
                    var same =
                        (saved.CustomerId, saved.Kind, saved.DeviceId) == (body.CustomerId, body.Kind, register.DeviceId)
                        && (body.Kind == TenderKinds.Credit ? saved.Amount == body.Amount : saved.Points == body.Points);
                    if (!same)
                        throw new RuleException("CONFLICT", "This hold was already used for something else.");
                    var renewed = await RenewAsync(scope, saved, ct);
                    return new Outcome<HoldReply>(
                        new HoldReply(request.RequestId, saved.View, true, IsoTime.Truncate(DateTimeOffset.UtcNow)),
                        renewed ? Audit(saved.View) : null
                    );
                }
                var hold = await TakeAsync(scope, body.Id, body.CustomerId, body.Kind, body.Amount, body.Points, ct);
                return new Outcome<HoldReply>(
                    new HoldReply(request.RequestId, hold.View, ConfirmedAt: IsoTime.Truncate(DateTimeOffset.UtcNow)),
                    Audit(hold.View)
                );
            },
            ct
        );

    /// <summary>Gives a hold back. Doing it twice is harmless; one that already paid for a sale stays spent.</summary>
    public Task<HoldReply> ReleaseAsync(
        RegisterScope register,
        Guid id,
        ReleaseRequest request,
        string appVersion,
        CancellationToken ct
    ) =>
        commands.RunAsync(
            "customer.hold.release",
            register.Context(appVersion),
            async scope =>
            {
                var claimed = (request.Release.OrgId, request.Release.SessionId);
                await AuthorizeAsync(scope, register, claimed, request.Proof, ct);
                var hold = await Hold.FindAsync(scope, id, ct);
                if (hold?.DeviceId != register.DeviceId)
                    throw new RuleException("NOT_FOUND", "This register holds nothing under that number.");
                if (hold.Status == Released && hold.RetiredHoldStart is null)
                    return new Outcome<HoldReply>(new HoldReply(request.RequestId, hold.View, true), null);
                if (hold.Status == Consumed)
                    throw new RuleException("CONFLICT", "This hold already paid for a sale.");
                await FreeAsync(scope, id, ct);
                var view = hold.View with { Status = Released };
                return new Outcome<HoldReply>(new HoldReply(request.RequestId, view), Audit(view));
            },
            ct
        );

    /// <summary>Checks a lapsed hold against the account as it stands, and sets it aside for another hour.</summary>
    /// <returns>Whether it had lapsed.</returns>
    internal static async Task<bool> RenewAsync(CommandScope scope, Hold hold, CancellationToken ct)
    {
        if (hold is not { Status: Held, Lapsed: true })
            return false;
        await HoldChecks.RequireRoomAsync(scope, hold.CustomerId, hold.Kind, hold.Amount, hold.Points, ct);
        await scope.Db.ExecuteAsync(
            $"UPDATE account_hold SET created_at = date_trunc('milliseconds', now()), updated_at = now() WHERE org_id = {scope.OrgId} AND id = {hold.Id}",
            ct
        );
        return true;
    }

    /// <summary>Lets go of what one payment set aside, unless a sale already spent it.</summary>
    internal static Task FreeAsync(CommandScope scope, Guid id, CancellationToken ct) =>
        scope.Db.ExecuteAsync(
            $"""
            UPDATE account_hold SET status = {Released}, released_by_merge=false, updated_at = now()
            WHERE org_id = {scope.OrgId} AND id = {id} AND (status = {Held} OR released_by_merge)
            """,
            ct
        );

    private const string Held = "held";
    private const string Released = "released";
    private const string Consumed = "consumed";

    private static async Task AuthorizeAsync(
        CommandScope scope,
        RegisterScope register,
        (Guid, Guid) claimed,
        string proof,
        CancellationToken ct
    ) => await CashierSessions.RequireAsync(scope, register, claimed, proof, Permissions.Sell, null, ct);

    /// <summary>Checks what the customer has left and sets it aside for the acting cashier.</summary>
    internal static async Task<Hold> TakeAsync(
        CommandScope scope,
        Guid id,
        Guid customerId,
        string kind,
        long? amount,
        int? points,
        CancellationToken ct
    )
    {
        var account = await HoldChecks.RequireRoomAsync(scope, customerId, kind, amount, points, ct);
        long? pointValue = kind == TenderKinds.Credit ? null : account.PointValue;
        var context = scope.Context;
        await scope.Db.ExecuteAsync(
            $"""
            INSERT INTO account_hold (id, org_id, customer_id, kind, amount, points, point_value, branch_id, device_id, cashier_id)
            VALUES ({id}, {scope.OrgId}, {customerId}, {kind}, {amount}, {points}, {pointValue}, {context.BranchId},
              {context.DeviceId}, {context.ActorId})
            """,
            ct
        );
        return new Hold(
            id,
            customerId,
            kind,
            amount,
            points,
            pointValue,
            Held,
            context.DeviceId!.Value,
            context.BranchId!.Value,
            context.ActorId!.Value
        );
    }

    private static AuditDetails Audit(HoldView hold) =>
        new(
            new JsonObject
            {
                ["id"] = hold.Id.ToString(),
                ["customerId"] = hold.CustomerId.ToString(),
                ["kind"] = hold.Kind,
                ["amount"] = hold.Amount,
                ["points"] = hold.Points,
                ["status"] = hold.Status,
            }
        )
        {
            Entity = "customer",
            EntityId = hold.CustomerId,
        };
}
