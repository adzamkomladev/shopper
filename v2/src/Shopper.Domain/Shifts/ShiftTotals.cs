using Shopper.Domain.Refunds;
using Shopper.Domain.Sales;

namespace Shopper.Domain.Shifts;

public sealed record ShiftSales(int Count, long Gross, long Tax);

public sealed record ShiftRefunds(int Count, long Total);

public sealed record ShiftTender(string Tender, long Sales, long Refunds, long Expected);

public sealed record ShiftCash(long Float, long Sales, long Refunds, long Drops, long Expected);

public sealed record ShiftPayments(long Cash, long Momo);

public sealed record ShiftAccount(long Sales, ShiftPayments Payments, long Refunds, long Points, long PointsValue);

public sealed record TenderVariance(string Tender, long Expected, long Declared, long Variance);

public sealed record ShiftComparison(List<TenderVariance> Variances, long Threshold, bool ApprovalRequired);

/// <summary>What the drawer and terminals should hold, including sales still waiting for the box.</summary>
public sealed record ShiftTotals(
    ShiftSales Sales,
    ShiftRefunds Refunds,
    List<ShiftTender> Tenders,
    ShiftAccount Account,
    ShiftCash Cash
)
{
    public static ShiftTotals From(
        long opening,
        IReadOnlyList<SaleSnapshot> sales,
        IReadOnlyList<RefundSnapshot> refunds,
        IEnumerable<long> drops,
        IReadOnlyList<(string Method, long Amount)> payments
    )
    {
        var tenders = sales.SelectMany(s => s.Tenders).ToList();
        long Taken(string kind) => Money.Sum(tenders.Where(t => t.Kind == kind).Select(t => t.Amount));
        long Repaid(string kind) => Money.Sum(refunds.Where(r => r.Tender.Kind == kind).Select(r => r.Total));
        long Paid(string method) => Money.Sum(payments.Where(p => p.Method == method).Select(p => p.Amount));
        ShiftTender Terminal(string kind)
        {
            var paid = Taken(kind);
            var returned = Repaid(kind);
            return new ShiftTender(kind, paid, returned, Money.Subtract(paid, returned));
        }

        // Change already includes cash rounding. Only cash payments onto accounts pass through this drawer.
        var cash = Money.Subtract(Taken(TenderKinds.Cash), Money.Sum(sales.Select(s => s.Change)));
        var returned = Repaid(TenderKinds.Cash);
        var dropped = Money.Sum(drops);
        var account = new ShiftPayments(Paid(TenderKinds.Cash), Paid(TenderKinds.Momo));
        var drawer = Money.Sum([opening, cash, -returned, account.Cash, -dropped]);
        return new ShiftTotals(
            new(sales.Count, Money.Sum(sales.Select(s => s.Total)), Money.Sum(sales.Select(s => s.Totals.Levies))),
            new(refunds.Count, Money.Sum(refunds.Select(r => r.Total))),
            [new(TenderKinds.Cash, cash, returned, drawer), Terminal(TenderKinds.Card), Terminal(TenderKinds.Momo)],
            new(
                Taken(TenderKinds.Credit),
                account,
                Money.Sum(refunds.Select(r => r.AccountCredit)),
                tenders.Where(t => t.Kind == TenderKinds.Loyalty).Sum(t => t.Points ?? 0),
                Taken(TenderKinds.Loyalty)
            ),
            new(opening, cash, returned, dropped, drawer)
        );
    }

    /// <summary>A surplus on one terminal cannot hide a shortage on another. The limit applies to each separately.</summary>
    public ShiftComparison Compare(long cash, long card, long momo, long threshold)
    {
        var variances = Tenders
            .Select(t =>
            {
                var declared = t.Tender switch
                {
                    TenderKinds.Cash => cash,
                    TenderKinds.Card => card,
                    TenderKinds.Momo => momo,
                    _ => throw new InvalidOperationException("Unknown shift tender."),
                };
                return new TenderVariance(t.Tender, t.Expected, declared, Money.Subtract(declared, t.Expected));
            })
            .ToList();
        return new ShiftComparison(variances, threshold, variances.Any(v => Math.Abs(v.Variance) > threshold));
    }
}
