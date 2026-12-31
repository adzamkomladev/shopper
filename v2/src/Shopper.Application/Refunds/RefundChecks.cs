using Shopper.Domain;
using Shopper.Domain.Customers;
using Shopper.Domain.Refunds;
using Shopper.Domain.Sales;

namespace Shopper.Application.Refunds;

/// <summary>Recomputes a refund from the sale on record. The till's arithmetic is never trusted.</summary>
internal static class RefundChecks
{
    /// <summary>
    /// Rounding follows the cash already paid back, and a register that was offline may not know of another's refund. Two
    /// roundings of up to 5 pesewas can differ by just under ten, so that much is honest. v1 stopped at five and refused
    /// some genuine second refunds.
    /// </summary>
    private const long RoundingBound = RefundShares.RoundingStep;

    public static void Lines(RefundSnapshot refund, SoldSale sold)
    {
        var lines = sold.Sale.Lines.ToDictionary(l => l.Id);
        if (refund.Lines.DistinctBy(l => l.OriginalLineId).Count() != refund.Lines.Count)
            throw new RuleException("INVALID_REFERENCE", "A line of this refund is there twice.");
        foreach (var line in refund.Lines)
        {
            if (
                !lines.TryGetValue(line.OriginalLineId, out var original)
                || (original.ProductId, original.Name, original.BaseUnit) != (line.ProductId, line.Name, line.BaseUnit)
            )
                throw new RuleException("INVALID_REFERENCE", $"{line.Name} does not match a line of the sale.");
            if (sold.FinalSale.GetValueOrDefault(line.ProductId))
                throw new RuleException("FINAL_SALE", $"{line.Name} is a final sale and cannot be returned.");
            var (before, quantity) = (sold.Refunded.GetValueOrDefault(line.OriginalLineId), line.Tax.QuantityThousandths);
            if (quantity > original.Tax.QuantityThousandths - before)
                throw new RuleException("REFUND_EXCEEDS_SALE", $"More {line.Name} came back than was sold.");
            if (RefundShares.Tax(original.Tax, before, before + quantity) == line.Tax)
                continue;
            throw before > 0 && RefundShares.Tax(original.Tax, 0, quantity) == line.Tax
                ? new RuleException("REFUND_CONFLICT", $"Another register already took some {line.Name} back.")
                : new RuleException("INVALID_REFERENCE", $"The tax on {line.Name} is not its share of the sale's.");
        }
        if (SaleTotals.Of(refund.Lines.Select(l => l.Tax)) != refund.Totals)
            throw new RuleException("INVALID_TOTALS", "The refund total does not match its lines.");
    }

    public static void Payout(RefundSnapshot refund, string rounding)
    {
        var rounds = refund.Tender.Kind == TenderKinds.Cash && rounding == Settlement.RoundToTenPesewas;
        var gross = Money.Subtract(Money.Subtract(refund.Totals.Gross, refund.AccountCredit), refund.PointsValue);
        var honest = rounds
            ? Math.Abs(refund.CashRounding) < RoundingBound && refund.Total % RoundingBound == 0
            : refund.CashRounding == 0;
        if (!honest || refund.Total != Money.Add(gross, refund.CashRounding))
            throw new RuleException("INVALID_TOTALS", "The money paid out does not match the refund.");
    }

    /// <summary>
    /// A till may not pay out in cash what the sale owes back to the account or in points. Two registers that refunded the
    /// same sale offline may both have credited it: the refund stands, cut to what was left.
    /// </summary>
    public static RefundShare Split(RefundSnapshot refund, RefundState state)
    {
        var owed = RefundShares.Allocate(refund.Totals.Gross, state);
        if (
            refund.AccountCredit < owed.Account
            || refund.PointsReturned < owed.Points
            // Two registers can each credit all of it, but nobody can credit more than the sale ever took.
            || refund.AccountCredit > state.Charged
            || refund.PointsReturned > state.Redeemed
            || refund.PointsValue != Loyalty.Worth(refund.PointsReturned, state.PerPoint)
        )
            throw new RuleException("INVALID_TOTALS", "The refund does not return what the sale took from the account.");
        var points = Math.Min(refund.PointsReturned, Math.Max(0, state.Redeemed - state.Returned));
        return new RefundShare(
            Math.Min(refund.AccountCredit, Math.Max(0, Money.Subtract(state.Charged, state.Credited))),
            points,
            Loyalty.Worth(points, state.PerPoint)
        );
    }
}
