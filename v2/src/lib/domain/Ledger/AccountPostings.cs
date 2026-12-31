using Shopper.Domain.Refunds;
using Shopper.Domain.Sales;

namespace Shopper.Domain.Ledger;

/// <summary>What refunds and customer accounts do to the books. A sale on account is already in its sale's entry.</summary>
public static class AccountPostings
{
    /// <summary>
    /// Sales returned before tax, every levy back, and the payout out of its account. When two registers refunded the same
    /// sale offline and both credited the account, what could not be credited stays with the shop as an over.
    /// </summary>
    public static IReadOnlyList<Posting> Of(
        RefundSnapshot refund,
        RefundShare share,
        IReadOnlyDictionary<Guid, long> unitCosts,
        long earnTakenBack
    )
    {
        var totals = refund.Totals;
        var kept = Money.Subtract(
            Money.Add(refund.AccountCredit, refund.PointsValue),
            Money.Add(share.Account, share.PointsValue)
        );
        return SalePostings.Balanced([
            new("sales_returns", Money.Subtract(totals.Gross, totals.Levies)),
            new("vat", totals.Vat),
            new("nhil", totals.Nhil),
            new("getfund", totals.Getfund),
            new("covid", totals.Covid),
            new(Accounts.Rounding, refund.CashRounding),
            new(Accounts.ForTender(refund.Tender.Kind), -refund.Total),
            new(Accounts.Receivables, -share.Account),
            new(Accounts.Loyalty, -share.PointsValue),
            new("over_short", -kept),
            .. refund
                .Lines.Where(l => unitCosts.ContainsKey(l.ProductId))
                .SelectMany(l => Restocked(l.Tax.QuantityThousandths, unitCosts[l.ProductId])),
            new(Accounts.Loyalty, earnTakenBack),
            new(Accounts.Rewards, -earnTakenBack),
        ]);
    }

    public static IReadOnlyList<Posting> Payment(string method, long amount) =>
        [new(Accounts.ForTender(method), amount), new(Accounts.Receivables, -amount)];

    public static IReadOnlyList<Posting> Interest(long amount) => [new(Accounts.Receivables, amount), new("interest", -amount)];

    /// <summary>Lapsed points: the shop no longer owes what they were worth when they were earned.</summary>
    public static IReadOnlyList<Posting> Expired(long worth) => [new(Accounts.Loyalty, worth), new(Accounts.Rewards, -worth)];

    private static IEnumerable<Posting> Restocked(long quantity, long unitCost)
    {
        var cost = Money.LineTotal(unitCost, quantity);
        return [new(Accounts.Inventory, cost), new(Accounts.CostOfGoods, -cost)];
    }
}
