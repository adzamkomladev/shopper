namespace Shopper.Domain.Sales;

/// <summary>What the tenders so far leave to pay. Only cash rounds and gives change; every other tender pays exactly.</summary>
public sealed record Settlement(long Gross, long RoundingLine, long Total, long NonCash, long Cash, long Balance, long Change)
{
    private const long TenPesewas = 1_000;

    public const string RoundToTenPesewas = "10p";
    public const string NoRounding = "none";

    public static Settlement Of(long gross, IReadOnlyCollection<SaleTender> tenders, string rounding, bool payingCash = false)
    {
        var nonCash = Money.Sum(tenders.Where(t => t.Kind != TenderKinds.Cash).Select(t => t.Amount));
        if (nonCash > gross)
            throw new RuleException("TENDER_OVERPAID", "Card and MoMo cannot take more than the sale total.");
        var remaining = Money.Subtract(gross, nonCash);
        var rounds = rounding == RoundToTenPesewas && (payingCash || tenders.Any(t => t.Kind == TenderKinds.Cash));
        var due = rounds ? Money.RoundCash(remaining, TenPesewas) : remaining;
        var line = Money.Subtract(due, remaining);
        var cash = Money.Sum(tenders.Where(t => t.Kind == TenderKinds.Cash).Select(t => t.Amount));
        return new Settlement(
            gross,
            line,
            Money.Add(gross, line),
            nonCash,
            cash,
            Math.Max(0, Money.Subtract(due, cash)),
            Math.Max(0, Money.Subtract(cash, due))
        );
    }
}
