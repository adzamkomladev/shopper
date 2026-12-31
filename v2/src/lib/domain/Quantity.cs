using System.Globalization;

namespace Shopper.Domain;

/// <summary>Quantities are integer thousandths: 1.5 kg is 1500.</summary>
public static class Quantity
{
    public const long One = 1_000;

    /// <summary>"3", "0.75", "1.236"</summary>
    public static string Format(long thousandths) => ((decimal)thousandths / One).ToString("0.###", CultureInfo.InvariantCulture);

    /// <summary>Reads what a person types, to at most three decimal places.</summary>
    public static bool TryParse(string? text, out long thousandths)
    {
        thousandths = 0;
        const NumberStyles styles =
            NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite;
        if (!decimal.TryParse(text, styles, CultureInfo.InvariantCulture, out var value) || value > 1_000_000)
            return false;
        if (value * One != decimal.Truncate(value * One))
            return false;
        thousandths = (long)(value * One);
        return true;
    }
}
