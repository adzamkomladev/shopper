using Shopper.Domain.Catalogue;

namespace Shopper.Domain.Sales;

/// <summary>Prices and taxes a basket. The native till and the browser checkout both sell through this one path.</summary>
public static class Quoting
{
    public static Quote Basket(References refs, Guid branchId, DateTimeOffset at, IReadOnlyList<DraftLine> lines)
    {
        var quoted = lines.Select(line => TryLine(refs, branchId, at, line)).ToList();
        return new Quote(quoted, SaleTotals.Of(quoted.Where(l => l.Line is not null).Select(l => l.Line!.Tax)));
    }

    private static QuotedLine TryLine(References refs, Guid branchId, DateTimeOffset at, DraftLine draft)
    {
        try
        {
            return new QuotedLine(draft, Line(refs, branchId, at, draft), null, null);
        }
        catch (RuleException refused)
        {
            // A price or product can leave the catalogue while it sits in a basket: show it, and keep it out of the total.
            var name = refs.Products.GetValueOrDefault(draft.ProductId)?.Name;
            var line = new QuotedLine(draft, null, refused.Code, refused.Message);
            return name is null ? line : line with { Name = name };
        }
    }

    public static SaleLine Line(References refs, Guid branchId, DateTimeOffset at, DraftLine draft)
    {
        if (refs.Products.GetValueOrDefault(draft.ProductId) is not { ArchivedAt: null } product)
            throw new RuleException("PRODUCT_UNKNOWN", "This product is no longer sold.");
        var price = refs.PriceAt(product.Id, branchId, at)
            ?? throw new RuleException("PRICE_MISSING", $"{product.Name} has no price today.");
        var on = Accra.Day(at);
        var rule = refs.RuleOn(on) ?? throw new RuleException("TAX_RULE_MISSING", "No tax rule covers today.");
        var input = new TaxInput(
            TaxRates.From(rule),
            on,
            product.TaxClass,
            refs.Settings.PriceMode,
            refs.RegisteredOn(on),
            draft.Override?.Price ?? price.Amount,
            draft.QuantityThousandths
        );
        return new SaleLine(
            draft.Id,
            product.Id,
            price.Id,
            product.Sku,
            product.Name,
            product.BaseUnit,
            Taxed(input, draft),
            draft.Discount,
            draft.Override is { } changed ? new PriceOverride(price.Amount, changed.Reason, changed.ApproverId) : null,
            draft.Label is { } label ? new LineLabel(label.Kind, label.Code, label.OriginalPriceId) : null
        );
    }

    private static TaxSnapshot Taxed(TaxInput input, DraftLine draft)
    {
        if (draft.Label is not { Kind: LabelKinds.Price, Gross: { } encoded, OriginalQuantityThousandths: { } labelled })
            return Tax.Line(input, draft.Discount);
        return Tax.FromGross(input, Money.MulRatio(encoded, draft.QuantityThousandths, labelled), draft.Discount);
    }
}
