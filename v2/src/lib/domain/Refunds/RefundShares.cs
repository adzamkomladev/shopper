using Shopper.Domain.Customers;
using Shopper.Domain.Sales;

namespace Shopper.Domain.Refunds;

/// <summary>What a sale put on the customer's account and took in points, and what its refunds already gave back.</summary>
public sealed record RefundState(long Charged = 0, long Credited = 0, int Redeemed = 0, long RedeemedValue = 0, int Returned = 0)
{
    public long PerPoint => Redeemed == 0 ? 0 : Money.MulRatio(RedeemedValue, 1, Redeemed);
}

/// <summary>How a refund is paid back: to the account first, then as points, and the rest in money.</summary>
public sealed record RefundShare(long Account, int Points, long PointsValue);

public static class RefundShares
{
    /// <summary>Cash rounds on everything refunded so far, so two part refunds pay what one whole refund would.</summary>
    public const long RoundingStep = 1_000;

    /// <summary>
    /// The tax of the units between <paramref name="before"/> and <paramref name="after"/> of a sold line. Shares are cut
    /// from the running total, so however a line comes back its parts add up to exactly what was sold.
    /// </summary>
    public static TaxSnapshot Tax(TaxSnapshot sold, long before, long after)
    {
        if (before < 0 || after > sold.QuantityThousandths || before >= after)
            throw new RuleException("REFUND_EXCEEDS_SALE", "That is more than was sold and not yet returned.");
        long UpTo(long amount, long quantity) =>
            quantity == sold.QuantityThousandths ? amount : Money.MulRatio(amount, quantity, sold.QuantityThousandths);
        long Share(long amount) => Money.Subtract(UpTo(amount, after), UpTo(amount, before));
        var share = sold with
        {
            Base = Share(sold.Base),
            Vat = Share(sold.Vat),
            Nhil = Share(sold.Nhil),
            Getfund = Share(sold.Getfund),
            Covid = Share(sold.Covid),
            Gross = Share(sold.Gross),
            Discount = Share(sold.Discount),
            QuantityThousandths = after - before,
        };
        var parts = Money.Sum([share.Base, share.Vat, share.Nhil, share.Getfund, share.Covid]);
        return share with { RoundingAdjustment = Money.Subtract(share.Gross, parts) };
    }

    public static RefundShare Allocate(long gross, RefundState state)
    {
        var account = Math.Max(0, Math.Min(gross, Money.Subtract(state.Charged, state.Credited)));
        if (state.PerPoint <= 0)
            return new RefundShare(account, 0, 0);
        var points = (int)Math.Min(state.Redeemed - state.Returned, (gross - account) / state.PerPoint);
        return new RefundShare(account, points, Loyalty.Worth(points, state.PerPoint));
    }

    /// <summary>What leaves the drawer or card machine for <paramref name="gross"/>, and the cash rounding in it.</summary>
    public static (long Total, long CashRounding) Payout(string tender, long priorCash, long gross, string rounding)
    {
        if (tender != TenderKinds.Cash || rounding != Settlement.RoundToTenPesewas)
            return (gross, 0);
        var total = Money.Subtract(
            Money.RoundCash(Money.Add(priorCash, gross), RoundingStep),
            Money.RoundCash(priorCash, RoundingStep)
        );
        return (total, Money.Subtract(total, gross));
    }
}
