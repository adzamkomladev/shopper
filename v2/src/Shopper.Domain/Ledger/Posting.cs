using Shopper.Domain.Sales;

namespace Shopper.Domain.Ledger;

/// <summary>One side of a journal entry: a debit is positive, a credit negative.</summary>
public sealed record Posting(string Account, long Amount);

public static class Accounts
{
    public const string CashDrawer = "cash_drawer";
    public const string Sales = "sales";
    public const string Rounding = "rounding";
    public const string CostOfGoods = "cogs";
    public const string Inventory = "inventory";
    public const string Receivables = "receivables";
    public const string Loyalty = "loyalty";
    public const string Rewards = "rewards";

    /// <summary>The account each way of paying lands in.</summary>
    public static string ForTender(string kind) =>
        kind switch
        {
            TenderKinds.Cash => CashDrawer,
            TenderKinds.Momo => "momo_clearing",
            TenderKinds.Card => "card_clearing",
            TenderKinds.Credit => Receivables,
            TenderKinds.Loyalty => Loyalty,
            _ => throw new RuleException("INVALID_EVENT", $"Unknown payment kind {kind}."),
        };
}

public static class SalePostings
{
    /// <summary>
    /// What a sale does to the books: each tender in (cash net of change), sales before tax, every levy as the till
    /// charged it, cash rounding, the goods at their last received cost, and what the points it earned are worth.
    /// </summary>
    public static IReadOnlyList<Posting> Of(SaleSnapshot sale, IReadOnlyDictionary<Guid, long> unitCosts, long earned = 0)
    {
        var totals = sale.Totals;
        IEnumerable<Posting> lines =
        [
            .. sale.Tenders.Select(t => new Posting(Accounts.ForTender(t.Kind), t.Amount)),
            new(Accounts.CashDrawer, -sale.Change),
            new(Accounts.Sales, -Money.Subtract(totals.Gross, totals.Levies)),
            new("vat", -totals.Vat),
            new("nhil", -totals.Nhil),
            new("getfund", -totals.Getfund),
            new("covid", -totals.Covid),
            new(Accounts.Rounding, -sale.CashRounding),
            .. sale.Lines.Where(l => unitCosts.ContainsKey(l.ProductId)).SelectMany(l => Cost(l, unitCosts[l.ProductId])),
            new(Accounts.Rewards, earned),
            new(Accounts.Loyalty, -earned),
        ];
        return Balanced(lines);
    }

    /// <summary>One line per account, zeros dropped. An entry that does not sum to zero is a bug, never a record.</summary>
    public static IReadOnlyList<Posting> Balanced(IEnumerable<Posting> lines)
    {
        var merged = lines
            .GroupBy(l => l.Account)
            .Select(g => new Posting(g.Key, Money.Sum(g.Select(l => l.Amount))))
            .Where(l => l.Amount != 0)
            .ToList();
        return Money.Sum(merged.Select(l => l.Amount)) == 0
            ? merged
            : throw new RuleException("UNBALANCED", "The journal entry does not balance.");
    }

    private static IEnumerable<Posting> Cost(SaleLine line, long unitCost)
    {
        var cost = Money.LineTotal(unitCost, line.Tax.QuantityThousandths);
        return [new(Accounts.CostOfGoods, cost), new(Accounts.Inventory, -cost)];
    }
}
