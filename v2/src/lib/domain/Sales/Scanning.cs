using System.Globalization;
using Shopper.Domain.Catalogue;

namespace Shopper.Domain.Sales;

/// <summary>Turns a scanned code into a basket line: an exact barcode wins, then an EAN-13 scale label.</summary>
public static class Scanning
{
    /// <param name="byCode">Looks up an exact product barcode.</param>
    public static DraftLine Resolve(
        References refs,
        IReadOnlyList<LabelMapping> mappings,
        Func<string, (Guid ProductId, int Quantity)?> byCode,
        Guid branchId,
        string code,
        DateTimeOffset at
    )
    {
        if (byCode(code) is { } exact)
            return new DraftLine(Guid.CreateVersion7(), exact.ProductId, exact.Quantity);
        if (code.Length != 13 || code[0] != '2' || !code.All(char.IsAsciiDigit))
            throw Unknown(code);
        if (!ValidChecksum(code))
            throw new RuleException("CHECKSUM_INVALID", $"{code} did not scan cleanly. Scan it again.");
        var prefix = int.Parse(code.AsSpan(0, 2), CultureInfo.InvariantCulture);
        var mapping = mappings.FirstOrDefault(m => m.Prefix == prefix)
            ?? throw new RuleException("MAPPING_MISSING", $"Labels starting with {prefix} are not set up in this shop.");
        var item = Field(code, mapping.Product);
        var productId = byCode(item)?.ProductId ?? throw Unknown(item);
        var value = long.Parse(Field(code, mapping.Value), CultureInfo.InvariantCulture);
        return mapping.Kind == LabelKinds.Weight
            ? Weighed(refs, productId, mapping, code, value)
            : Priced(refs, productId, mapping, code, value, branchId, at);
    }

    private static DraftLine Weighed(References refs, Guid productId, LabelMapping mapping, string code, long value)
    {
        var unit = refs.Products.GetValueOrDefault(productId)?.BaseUnit;
        if (unit is not ("kg" or "g"))
            throw new RuleException("UNIT_INVALID", "This product is not sold by weight.");
        var numerator = (Int128)value * (mapping.Unit == "kg" ? 1000 : 1) * 1000;
        var denominator = (Int128)PowerOfTen(mapping.Decimals) * (unit == "kg" ? 1000 : 1);
        if (numerator == 0 || numerator % denominator != 0)
            throw new RuleException("QUANTITY_INVALID", "The label's weight cannot be read.");
        var label = new DraftLabel(LabelKinds.Weight, code, null, null, null);
        return new DraftLine(Guid.CreateVersion7(), productId, Money.Bounded(numerator / denominator), Label: label);
    }

    /// <summary>The encoded gross is what the customer pays; the quantity is that over the unit price, half-up.</summary>
    private static DraftLine Priced(
        References refs,
        Guid productId,
        LabelMapping mapping,
        string code,
        long value,
        Guid branchId,
        DateTimeOffset at
    )
    {
        if (value == 0)
            throw new RuleException("AMOUNT_INVALID", "The label has no price on it.");
        if (refs.Settings.PriceMode == PriceModes.Exclusive)
            throw new RuleException(
                "PRICE_LABEL_EXCLUSIVE",
                "Price labels need shelf prices that include tax. Use a weight label."
            );
        if (refs.PriceAt(productId, branchId, at) is not { Amount: > 0 } price)
            throw new RuleException("PRICE_MISSING", "This product has no price today.");
        var gross = Money.MulRatio(value, PowerOfTen(4 - mapping.Decimals), 1);
        var quantity = Money.MulRatio(gross, 1000, price.Amount);
        if (quantity <= 0)
            throw new RuleException("QUANTITY_INVALID", "The label's price gives no valid quantity.");
        var label = new DraftLabel(LabelKinds.Price, code, price.Id, gross, quantity);
        return new DraftLine(Guid.CreateVersion7(), productId, quantity, Label: label);
    }

    public static bool ValidChecksum(string code)
    {
        var sum = code.Take(12).Select((digit, i) => (digit - '0') * (i % 2 == 0 ? 1 : 3)).Sum();
        return (10 - sum % 10) % 10 == code[12] - '0';
    }

    public static string Field(string code, LabelField field) => code.Substring(field.Start, field.Length);

    public static long PowerOfTen(int exponent) => Enumerable.Repeat(10L, exponent).Aggregate(1L, (a, b) => a * b);

    private static RuleException Unknown(string code) => new("PRODUCT_UNKNOWN", $"No product has the code {code}.");
}
