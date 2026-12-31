using Shopper.Domain.Shifts;

namespace Shopper.Domain.Ledger;

/// <summary>What closing a shift does to the books. Its sales, refunds and payments are already in their own entries.</summary>
public static class ShiftPostings
{
    /// <summary>Every drop moves from the drawer to the safe, and what a count is out by lands in over and short.</summary>
    public static IReadOnlyList<Posting> Of(ZReport report) =>
        SalePostings.Balanced([
            new("cash_safe", report.Cash.Drops),
            new(Accounts.CashDrawer, -report.Cash.Drops),
            .. report.Variances.SelectMany(v =>
                new Posting[] { new(Accounts.ForTender(v.Tender), v.Variance), new("over_short", -v.Variance) }
            ),
        ]);
}
