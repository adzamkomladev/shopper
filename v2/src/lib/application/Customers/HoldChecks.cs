using Shopper.Domain;
using Shopper.Domain.Customers;
using Shopper.Domain.Sales;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Customers;

/// <summary>Whether a customer still has the credit or the points a payment asks for.</summary>
internal static class HoldChecks
{
    /// <returns>The account the payment fits on.</returns>
    public static async Task<AccountView> RequireRoomAsync(
        CommandScope scope,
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
        return account;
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
}
