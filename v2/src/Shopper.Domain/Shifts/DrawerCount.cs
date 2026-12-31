using System.Globalization;
using System.Text.Json.Serialization;

namespace Shopper.Domain.Shifts;

/// <summary>The blind count: how many of each note and coin, and what the card and MoMo terminals say they took.</summary>
/// <param name="Counts">Pieces by face, as v1 keyed them. A face that is not there was not found in the drawer.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record DrawerCount(Dictionary<string, int> Counts, long Cash, long Card, long Momo)
{
    /// <summary>Ghana's cash, from the 200 cedi note to the one pesewa coin.</summary>
    public static readonly int[] Faces =
    [
        2_000_000,
        1_000_000,
        500_000,
        200_000,
        100_000,
        50_000,
        20_000,
        10_000,
        5_000,
        2_000,
        1_000,
        500,
        100,
    ];

    public const int MostPieces = 100_000;

    public static DrawerCount Of(Dictionary<string, int> counts, long card, long momo, string invalid = "COUNT_INVALID")
    {
        if (Worth(counts) is not { } cash)
            throw new RuleException(invalid, $"Count each note and coin as a whole number up to {MostPieces:N0}.");
        if (!Pesewas(card) || !Pesewas(momo))
            throw new RuleException("AMOUNT_INVALID", "Type each machine's total, for example 200.00.");
        return new DrawerCount(counts.Where(c => c.Value > 0).ToDictionary(), cash, card, momo);
    }

    /// <summary>What the pieces add up to, or null when a face does not exist or a number cannot be right.</summary>
    public static long? Worth(Dictionary<string, int> counts)
    {
        var known = Faces.ToDictionary(f => f.ToString(CultureInfo.InvariantCulture));
        return counts.All(c => known.ContainsKey(c.Key) && c.Value is >= 0 and <= MostPieces)
            ? counts.Sum(c => (long)known[c.Key] * c.Value)
            : null;
    }

    /// <summary>A machine can refund more than it took this shift. Only its net total may be negative.</summary>
    public static bool TryTerminal(string? typed, out long amount)
    {
        var text = typed?.Trim() ?? "";
        var negative = text.StartsWith('-');
        if (!Money.TryParse(negative ? text[1..] : text, out amount) || !Pesewas(amount))
            return false;
        if (negative)
            amount = Money.Subtract(0, amount);
        return true;
    }

    internal static bool Pesewas(long amount) => amount is >= -Money.Max and <= Money.Max && amount % Money.Pesewa == 0;
}

/// <summary>What a counted shift keeps until it closes: the count, and the limit it is judged by.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record StoredCount(Dictionary<string, int> Counts, long Cash, long Card, long Momo, long Threshold)
{
    [JsonIgnore]
    public DrawerCount Count => new(Counts, Cash, Card, Momo);
}
