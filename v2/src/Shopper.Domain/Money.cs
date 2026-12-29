using System.Globalization;

namespace Shopper.Domain;

/// <summary>All money arithmetic. Amounts are integers: 1 GHS = 10,000. Quantities are thousandths, rates basis points.</summary>
public static class Money
{
    public const long Cedi = 10_000;
    public const long Pesewa = 100;

    /// <summary>JavaScript's safe integer range: v1 tills and the browser read these amounts as numbers.</summary>
    public const long Max = 9_007_199_254_740_991;

    public static long Bounded(Int128 value) =>
        value > Max || value < -Max ? throw new OverflowException("Money exceeds the safe integer range") : (long)value;

    /// <summary>Half-up on the magnitude, so a refund mirrors the sale it returns, ties included.</summary>
    public static Int128 Divide(Int128 value, Int128 denominator)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(denominator, Int128.Zero);
        var rounded = (Int128.Abs(value) + denominator / 2) / denominator;
        return value < 0 ? -rounded : rounded;
    }

    public static long Add(long a, long b) => Bounded((Int128)a + b);

    public static long Subtract(long a, long b) => Bounded((Int128)a - b);

    public static long Sum(IEnumerable<long> amounts) => amounts.Aggregate(0L, Add);

    public static long MulRatio(long amount, long numerator, long denominator) =>
        Bounded(Divide((Int128)amount * numerator, denominator));

    public static long MulQuantity(long amount, long thousandths) => MulRatio(amount, thousandths, 1_000);

    public static long MulRate(long amount, int basisPoints) => MulRatio(amount, basisPoints, 10_000);

    /// <summary>Rounds half-up to a multiple of <paramref name="step"/>.</summary>
    public static long RoundCash(long amount, long step) => Bounded(Divide(amount, step) * step);

    /// <summary>A quantity at its unit cost, to the pesewa: a document adds the rounded lines it prints.</summary>
    public static long LineTotal(long unitCost, long thousandths) => RoundCash(MulQuantity(unitCost, thousandths), Pesewa);

    /// <summary>"1,234.50"</summary>
    public static string ToDecimal(long amount) =>
        ((decimal)Divide(amount, Pesewa) / 100).ToString("#,##0.00", CultureInfo.InvariantCulture);

    /// <summary>A saved value in an editable field must keep any fractions of a pesewa.</summary>
    public static string ToInput(long amount) => ((decimal)amount / Cedi).ToString("0.00##", CultureInfo.InvariantCulture);

    /// <summary>"GH₵ 1,234.50"</summary>
    public static string Format(long amount) => $"GH₵ {ToDecimal(amount)}";

    /// <summary>Reads what a person types ("1,234.5"), to at most four decimal places.</summary>
    public static bool TryParse(string? text, out long amount)
    {
        amount = 0;
        const NumberStyles styles =
            NumberStyles.AllowDecimalPoint
            | NumberStyles.AllowThousands
            | NumberStyles.AllowLeadingWhite
            | NumberStyles.AllowTrailingWhite;
        // "12,50" is twelve and a half to some people. It must not become twelve hundred and fifty.
        var groups = (text ?? "").Trim().Split('.')[0].Split(',');
        if (groups.Length > 1 && (groups[0].Length is 0 or > 3 || groups.Skip(1).Any(g => g.Length != 3)))
            return false;
        if (!decimal.TryParse(text, styles, CultureInfo.InvariantCulture, out var value) || value > Max / Cedi)
            return false;
        var units = value * Cedi;
        if (units != decimal.Truncate(units))
            return false;
        amount = (long)units;
        return true;
    }
}
