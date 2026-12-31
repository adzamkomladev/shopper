using Shopper.Application.Customers;
using Shopper.Domain;
using Shopper.Domain.Customers;
using Shopper.Domain.Refunds;
using Shopper.Domain.Sales;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Refunds;

/// <summary>A sale's effect on its customer's account as the ledgers hold it now.</summary>
/// <param name="TakenBack">The points earlier refunds took back.</param>
/// <param name="PaidBack">The money earlier refunds gave back, which those points were earned on.</param>
internal sealed record AccountMoves(
    RefundState State,
    Guid? ChargedTo,
    Guid? RedeemedBy,
    Guid? EarnedBy,
    int Unreversed,
    int TakenBack,
    long PaidBack,
    int EarnBps,
    long EarnValue
);

/// <summary>What a refund does to the customer's account: gives back credit and points, and takes back points earned.</summary>
internal static class RefundAccounts
{
    public static async Task<AccountMoves> ReadAsync(CommandScope scope, SaleSnapshot sale, CancellationToken ct)
    {
        var (org, id) = (scope.OrgId, sale.Id);
        var credit = await scope.Db.QueryAsync(
            $"""
            SELECT e.kind, e.customer_id, e.amount FROM credit_entry e
            LEFT JOIN refund r ON r.org_id = e.org_id AND r.id = e.refund_id
            WHERE e.org_id = {org} AND ((e.kind = 'charge' AND e.sale_id = {id})
              OR (e.kind = 'credit_note' AND r.original_sale_id = {id}))
            """,
            r => (Charge: r.GetString(0) == "charge", Customer: r.GetGuid(1), Amount: r.GetInt64(2)),
            ct
        );
        var points = await scope.Db.QueryAsync(
            $"""
            SELECT reason, customer_id, points, coalesce(rate_bps, 0), coalesce(point_value, 0) FROM loyalty_entry
            WHERE org_id = {org} AND sale_id = {id} AND reason IN ('earn', 'redeem', 'reverse')
            UNION ALL SELECT x.reason, x.customer_id, x.points, 0, 0 FROM loyalty_entry x
            JOIN loyalty_entry lot ON lot.org_id = x.org_id AND lot.id = x.lot_id
            WHERE x.org_id = {org} AND lot.sale_id = {id} AND x.reason = 'expire'
            """,
            r =>
                (Reason: r.GetString(0), Customer: r.GetGuid(1), Points: r.GetInt32(2), Bps: r.GetInt32(3), Value: r.GetInt64(4)),
            ct
        );
        var redeem = points.Find(p => p.Reason == "redeem");
        var earn = points.Find(p => p.Reason == "earn");
        var reversed = points.Where(p => p.Reason == "reverse").Select(p => p.Points).ToList();
        var paidBack = await scope.Db.FirstAsync(
            $"SELECT coalesce(sum(gross - points_value), 0)::bigint FROM refund WHERE org_id = {org} AND original_sale_id = {id}",
            r => r.GetInt64(0),
            ct
        );
        return new AccountMoves(
            new RefundState(
                Money.Sum(credit.Where(c => c.Charge).Select(c => c.Amount)),
                -Money.Sum(credit.Where(c => !c.Charge).Select(c => c.Amount)),
                -redeem.Points,
                Money.Sum(sale.Tenders.Where(t => t.Kind == TenderKinds.Loyalty).Select(t => t.Amount)),
                reversed.Where(p => p > 0).Sum()
            ),
            credit.Where(c => c.Charge).Select(c => (Guid?)c.Customer).FirstOrDefault(),
            redeem.Reason is null ? null : redeem.Customer,
            earn.Reason is null ? null : earn.Customer,
            // Points that lapsed are gone already; taking them back too would take the customer's other points.
            Math.Max(
                0,
                earn.Points + reversed.Where(p => p < 0).Sum() + points.Where(p => p.Reason == "expire").Sum(p => p.Points)
            ),
            -reversed.Where(p => p < 0).Sum(),
            paidBack,
            earn.Bps,
            earn.Value
        );
    }

    /// <returns>What the points taken back were worth when they were earned.</returns>
    public static async Task<long> SettleAsync(
        CommandScope scope,
        RefundSnapshot refund,
        RefundShare share,
        AccountMoves moves,
        DateTimeOffset at,
        CancellationToken ct
    )
    {
        var moved = new HashSet<Guid>();
        if (share.Account > 0)
        {
            var to = await CurrentAsync(moves.ChargedTo);
            await scope.Db.ExecuteAsync(
                $"""
                INSERT INTO credit_entry (org_id, customer_id, kind, amount, refund_id, reason, actor_id, occurred_at)
                VALUES ({scope.OrgId}, {to}, 'credit_note', {-share.Account}, {refund.Id}, {refund.Reason}, {refund.CashierId}, {at})
                """,
                ct
            );
        }
        if (share.Points > 0)
            await ReverseAsync(moves.RedeemedBy, share.Points);
        // Points were earned on money, so what comes back as points takes none away. Counted over everything given back so
        // far: a sale returned in small parts loses the points that one return would.
        var paid = Money.Add(moves.PaidBack, Money.Subtract(refund.Totals.Gross, share.PointsValue));
        var unearned = moves.EarnedBy is null
            ? 0
            : Math.Clamp(Loyalty.Earned(paid, moves.EarnBps, moves.EarnValue) - moves.TakenBack, 0, moves.Unreversed);
        if (unearned > 0)
            await ReverseAsync(moves.EarnedBy, -unearned);
        foreach (var id in moved)
            await AccountWakes.OneAsync(scope, id, ct);
        return Loyalty.Worth(Math.Max(0, unearned), moves.EarnValue);

        // Whoever was merged into someone else since: the ledger that lives on takes the entry.
        async Task<Guid> CurrentAsync(Guid? customer)
        {
            var id = await CustomerReader.CurrentIdAsync(scope.Db, scope.OrgId, customer!.Value, ct);
            moved.Add(id);
            return id;
        }

        async Task ReverseAsync(Guid? customer, int points)
        {
            var to = await CurrentAsync(customer);
            await scope.Db.ExecuteAsync(
                $"""
                INSERT INTO loyalty_entry (org_id, customer_id, reason, points, sale_id, refund_id, actor_id, occurred_at)
                VALUES ({scope.OrgId}, {to}, 'reverse', {points}, {refund.OriginalSaleId}, {refund.Id}, {refund.CashierId}, {at})
                """,
                ct
            );
        }
    }
}
