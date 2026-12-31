namespace Shopper.Domain.Sales;

/// <summary>How a basket's lines change, on a till and in a browser alike.</summary>
public static class BasketRules
{
    private const long LargestQuantity = 100_000_000;

    /// <summary>Another of the same thing raises its quantity. A scale label, or a line whose price was changed, stays its own line.</summary>
    /// <returns>The line that holds what was added.</returns>
    public static Guid Add(List<DraftLine> lines, DraftLine added)
    {
        var same = added.Label is null
            ? lines.FindIndex(l => l.ProductId == added.ProductId && l is { Label: null, Override: null })
            : -1;
        if (same < 0)
        {
            lines.Add(added);
            return added.Id;
        }
        var total = Within(lines[same].QuantityThousandths + added.QuantityThousandths);
        lines[same] = lines[same] with { QuantityThousandths = total };
        return lines[same].Id;
    }

    public static void SetQuantity(List<DraftLine> lines, Guid lineId, long thousandths, Func<Guid, string?> unitOf)
    {
        var at = lines.FindIndex(l => l.Id == lineId);
        if (at < 0)
            throw new RuleException("LINE_UNKNOWN", "That line is no longer in the basket.");
        if (unitOf(lines[at].ProductId) == "each" && thousandths % Quantity.One != 0)
            throw new RuleException("QUANTITY_INVALID", "This is sold whole. Enter 1, 2, 3…");
        // The manager agreed to the price for what was in front of them, not for whatever the line becomes.
        if (lines[at].Override is { ApproverId: not null } && thousandths > lines[at].QuantityThousandths)
            throw new RuleException(
                "OVERRIDE_QUANTITY",
                "A manager approved this price for a smaller quantity. Remove the line, or set it back to its list price, then ask again."
            );
        lines[at] = lines[at] with { QuantityThousandths = Within(thousandths) };
    }

    private static long Within(long thousandths) =>
        thousandths is > 0 and <= LargestQuantity
            ? thousandths
            : throw new RuleException("QUANTITY_INVALID", "Enter a quantity between 0.001 and 100,000.");
}
