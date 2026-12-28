using Shopper.Contracts;
using Shopper.Domain;
using Shopper.Domain.Customers;
using Shopper.Domain.Sales;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Customers;

internal sealed record Hold(
    Guid Id,
    Guid CustomerId,
    string Kind,
    long? Amount,
    int? Points,
    long? PointValue,
    string Status,
    Guid DeviceId,
    Guid BranchId,
    Guid CashierId
)
{
    /// <summary>What the hold pays. A point is worth what it was when the hold was taken.</summary>
    public long Worth => Amount ?? Loyalty.Worth(Points!.Value, PointValue!.Value);

    public HoldView View =>
        Kind == TenderKinds.Credit
            ? new HoldView(Id, CustomerId, Kind, Amount, Status)
            : new HoldView(Id, CustomerId, Kind, null, Status, Points, Worth);
}

/// <summary>What an accepted sale does to its customer's account: spends the holds behind it, then earns points.</summary>
internal static class SaleAccounts
{
    /// <summary>
    /// A payment on account or in points needs its own unspent hold: same customer, size, register, branch and cashier.
    /// One past its hour still settles, because the sale was made while it counted. Runs after the sale row is written.
    /// </summary>
    public static async Task SpendAsync(CommandScope scope, SaleSnapshot sale, DateTimeOffset at, CancellationToken ct)
    {
        foreach (var tender in sale.Tenders.Where(t => t.Kind is TenderKinds.Credit or TenderKinds.Loyalty))
        {
            var hold = await AccountHolds.FindAsync(scope, tender.Id, ct);
            var matches =
                hold is { Status: "held" }
                && (hold.Kind, hold.CustomerId, hold.Worth) == (tender.Kind, sale.Customer!.Id, tender.Amount)
                && hold.Points == (tender.Points is { } points ? checked((int)points) : null)
                && (hold.DeviceId, hold.BranchId, hold.CashierId) == (sale.DeviceId, sale.BranchId, sale.CashierId);
            if (!matches)
                throw new RuleException("INVALID_PAYMENT", "Nothing was set aside on the customer's account for this payment.");
            await scope.Db.ExecuteAsync(
                $"""
                UPDATE account_hold SET status = 'consumed', sale_id = {sale.Id}, updated_at = now()
                WHERE org_id = {scope.OrgId} AND id = {hold!.Id}
                """,
                ct
            );
            if (hold.Kind == TenderKinds.Credit)
                await scope.Db.ExecuteAsync(
                    $"""
                    INSERT INTO credit_entry (org_id, customer_id, kind, amount, sale_id, hold_id, actor_id, occurred_at)
                    VALUES ({scope.OrgId}, {hold.CustomerId}, 'charge', {tender.Amount}, {sale.Id}, {hold.Id}, {sale.CashierId}, {at})
                    """,
                    ct
                );
            else
                await scope.Db.ExecuteAsync(
                    $"""
                    INSERT INTO loyalty_entry (org_id, customer_id, reason, points, sale_id, hold_id, actor_id, occurred_at)
                    VALUES ({scope.OrgId}, {hold.CustomerId}, 'redeem', {-hold.Points}, {sale.Id}, {hold.Id}, {sale.CashierId}, {at})
                    """,
                    ct
                );
        }
    }

    /// <summary>
    /// Credits the points the sale earned: on the part paid in money, at the customer's tier or the shop's rate. The entry
    /// keeps both the rate and the worth, so a later change never alters it.
    /// </summary>
    /// <returns>What the earned points are worth, which the shop now owes.</returns>
    public static async Task<long> EarnAsync(
        CommandScope scope,
        SaleSnapshot sale,
        Guid? customerId,
        DateTimeOffset at,
        CancellationToken ct
    )
    {
        if (customerId is null || await LoyaltySettings.ReadAsync(scope.Db, scope.OrgId, ct) is not { Enabled: true } settings)
            return 0;
        var inPoints = Money.Sum(sale.Tenders.Where(t => t.Kind == TenderKinds.Loyalty).Select(t => t.Amount));
        var rate = await TierRateAsync(scope, customerId.Value, sale.Id, at, ct) ?? settings.EarnBps;
        var points = Loyalty.Earned(Money.Subtract(sale.Total, inPoints), rate, settings.PointValue);
        if (points == 0)
            return 0;
        await scope.Db.ExecuteAsync(
            $"""
            INSERT INTO loyalty_entry (org_id, customer_id, reason, points, sale_id, rate_bps, point_value, actor_id, occurred_at)
            VALUES ({scope.OrgId}, {customerId}, 'earn', {points}, {sale.Id}, {rate}, {settings.PointValue}, {sale.CashierId}, {at})
            """,
            ct
        );
        return Loyalty.Worth(points, settings.PointValue);
    }

    /// <summary>
    /// The best tier the customer's last 365 days of spending reached, with what customers merged into them spent and
    /// without the sale being earned on.
    /// </summary>
    private static Task<int?> TierRateAsync(
        CommandScope scope,
        Guid customerId,
        Guid saleId,
        DateTimeOffset at,
        CancellationToken ct
    ) =>
        scope.Db.FirstAsync(
            $"""
            SELECT t.earn_bps FROM loyalty_tier t
            WHERE t.org_id = {scope.OrgId} AND t.archived_at IS NULL AND t.earn_bps > 0 AND t.min_spend <= (
              SELECT coalesce(sum(s.total), 0) FROM sale s JOIN customer c ON c.org_id = s.org_id AND c.id = s.customer_id
              WHERE s.org_id = {scope.OrgId} AND (c.id = {customerId} OR c.merged_into_id = {customerId}) AND s.id <> {saleId}
                AND s.occurred_at <= {at} AND s.occurred_at > {at}::timestamptz - interval '365 days')
            ORDER BY t.min_spend DESC, t.earn_bps DESC LIMIT 1
            """,
            r => (int?)r.GetInt32(0),
            ct
        );
}
