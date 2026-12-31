using System.Globalization;

namespace Shopper.Desktop.Devices;

public enum ScaleState
{
    Steady,
    Moving,
    Empty,
    BelowZero,
    Overloaded,
}

/// <summary>
/// One line from a scale that sends its weight by itself, as most do: "ST,GS,+0001.234kg". ST is steady, US still moving
/// and OL too heavy.
/// </summary>
public sealed record ScaleReading(ScaleState State, long Milligrams)
{
    private const decimal Heaviest = 1_000_000_000;

    /// <summary>Null when the line is torn, or in a unit the shop does not sell by.</summary>
    public static ScaleReading? Parse(string line)
    {
        var fields = line.Split(',');
        var said = fields[0].Trim();
        if (fields.Length < 2 || said is not ("ST" or "US" or "OL"))
            return null;
        if (said == "OL")
            return new(ScaleState.Overloaded, 0);
        var weight = fields[^1].Trim();
        var each =
            weight.EndsWith("kg", StringComparison.OrdinalIgnoreCase) ? 1_000_000
            : weight.EndsWith("g", StringComparison.OrdinalIgnoreCase) ? 1_000
            : 0;
        if (each == 0)
            return null;
        var figures = weight[..^(each == 1_000 ? 1 : 2)].Trim();
        var below = figures.StartsWith('-');
        if (below || figures.StartsWith('+'))
            figures = figures[1..].Trim();
        if (
            !decimal.TryParse(figures, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value)
            || value > Heaviest / each
        )
            return null;
        var milligrams = (long)(value * each);
        return new(
            below && milligrams > 0 ? ScaleState.BelowZero
                : said == "US" ? ScaleState.Moving
                : milligrams == 0 ? ScaleState.Empty
                : ScaleState.Steady,
            milligrams
        );
    }

    /// <summary>The quantity to charge for, in thousandths of the unit, or null when this must not be charged for.</summary>
    public long? In(string unit) =>
        State != ScaleState.Steady ? null
        : unit == "g" ? Milligrams
        : unit == "kg" && Milligrams >= 500 ? (Milligrams + 500) / 1_000
        : null;
}
