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
                if (await FindAsync(scope, body.Id, ct) is { } saved)
                {
                    var same =
                        (saved.CustomerId, saved.Kind, saved.DeviceId) == (body.CustomerId, body.Kind, register.DeviceId)
                        && (body.Kind == TenderKinds.Credit ? saved.Amount == body.Amount : saved.Points == body.Points);
                    return same
                        ? new Outcome<HoldReply>(new HoldReply(request.RequestId, saved.View, true), null)
                        : throw new RuleException("CONFLICT", "This hold was already used for something else.");
                }
                var hold = await TakeAsync(scope, body.Id, body.CustomerId, body.Kind, body.Amount, body.Points, ct);
                return new Outcome<HoldReply>(new HoldReply(request.RequestId, hold.View), Audit(hold.View));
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
                var hold = await FindAsync(scope, id, ct);
                if (hold?.DeviceId != register.DeviceId)
                    throw new RuleException("NOT_FOUND", "This register holds nothing under that number.");
                if (hold.Status == Released)
                    return new Outcome<HoldReply>(new HoldReply(request.RequestId, hold.View, true), null);
                if (hold.Status == Consumed)
                    throw new RuleException("CONFLICT", "This hold already paid for a sale.");
                await scope.Db.ExecuteAsync(
                    $"UPDATE account_hold SET status = {Released}, updated_at = now() WHERE org_id = {scope.OrgId} AND id = {id}",
                    ct
                );
                var view = hold.View with { Status = Released };
                return new Outcome<HoldReply>(new HoldReply(request.RequestId, view), Audit(view));
            },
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
        var credit = kind == TenderKinds.Credit;
        if (
            credit
                ? amount is not > 0 || points is not null
                : kind != TenderKinds.Loyalty || points is not > 0 || amount is not null
        )
            throw new RuleException("MALFORMED", "A hold is for an amount of credit or a number of points.");
        var (customer, account) = await CustomerReader.AccountAsync(scope.Db, scope.OrgId, customerId, ct, hold: true);
        if (credit)
        {
            if (!account.Eligible)
                throw new RuleException("NOT_ELIGIBLE", $"{customer.Name} cannot buy on account.");
            if (amount > account.Available)
                throw new RuleException("CREDIT_LIMIT", $"{customer.Name} has {Money.Format(account.Available)} left on account.")
                {
                    Available = account.Available,
                };
        }
        else
            await CheckPointsAsync(scope, customer, account, points!.Value, ct);
        long? pointValue = credit ? null : account.PointValue;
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

    private static async Task CheckPointsAsync(
        CommandScope scope,
        Customer customer,
        AccountView account,
        int points,
        CancellationToken ct
    )
    {
        if (!account.LoyaltyEnabled)
            throw new RuleException("LOYALTY_OFF", "This shop does not take points at the moment.");
        if (customer.ArchivedAt is not null || customer.MergedIntoId is not null)
            throw new RuleException("ARCHIVED", $"{customer.Name} is archived.");
        var held = await scope.Db.FirstAsync(
            $"""
            SELECT coalesce(sum(points), 0)::int FROM account_hold WHERE org_id = {scope.OrgId} AND customer_id = {customer.Id}
              AND kind = 'loyalty' AND status = 'held' AND created_at > now() - interval '1 hour'
            """,
            r => r.GetInt32(0),
            ct
        );
        var available = Math.Max(0, account.Points - held);
        if (points > available)
            throw new RuleException("POINTS_SHORT", $"{customer.Name} has {available:N0} points to spend.")
            {
                Available = available,
            };
    }

    internal static Task<Hold?> FindAsync(CommandScope scope, Guid id, CancellationToken ct) =>
        scope.Db.FirstAsync(
            $"""
            SELECT id, customer_id, kind, amount, points, point_value, status, device_id, branch_id, cashier_id FROM account_hold
            WHERE org_id = {scope.OrgId} AND id = {id} FOR UPDATE
            """,
            r => new Hold(
                r.GetGuid(0),
                r.GetGuid(1),
                r.GetString(2),
                r.Maybe<long>(3),
                r.Maybe<int>(4),
                r.Maybe<long>(5),
                r.GetString(6),
                r.GetGuid(7),
                r.GetGuid(8),
                r.GetGuid(9)
            ),
            ct
        );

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
