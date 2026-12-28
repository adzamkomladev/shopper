using Shopper.Application.Catalogue;
using Shopper.Domain;
using Shopper.Domain.Catalogue;
using Shopper.Domain.Sales;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Sales;

/// <summary>Recomputes every line from the shop's own prices, tax rules and labels. The till's arithmetic is never trusted.</summary>
internal static class SaleReferences
{
    private const string Invalid = "INVALID_REFERENCE";

    public static async Task CheckAsync(CommandScope scope, SaleSnapshot sale, DateTimeOffset at, CancellationToken ct)
    {
        var on = Accra.Day(at);
        var refs = await CatalogueReader.ReferencesAsync(scope.Db, scope.OrgId, [], ct);
        var rule = refs.RuleOn(on) ?? throw new RuleException(Invalid, "No tax rule covers the day of this sale.");
        var prices = await PricesAsync(scope, sale, ct);
        var classes = await scope.Db.QueryAsync(
            $"SELECT code FROM tax_class WHERE org_id = {scope.OrgId}",
            r => r.GetString(0),
            ct
        );
        if (sale.Lines.DistinctBy(l => l.Id).Count() != sale.Lines.Count)
            throw new RuleException("INVALID_EVENT", "Two lines of this sale have the same identity.");
        foreach (var line in sale.Lines)
        {
            var current =
                prices.GetValueOrDefault(line.PriceId) is { } price
                && price.ProductId == line.ProductId
                && (price.BranchId is null || price.BranchId == sale.BranchId)
                && price.ValidFrom <= at
                && (price.ValidTo is null || price.ValidTo > at)
                && UnitPriceMatches(line, price.Amount);
            // Either price mode is accepted: a till may have quoted just before the shop's setting changed reached it.
            var taxed =
                line.Tax.Rule == TaxRates.From(rule)
                && line.Tax.On == on
                && line.Tax.Registered == refs.RegisteredOn(on)
                && line.Tax.Discount == line.Discount
                && line.Tax.PriceMode is PriceModes.Inclusive or PriceModes.Exclusive
                && classes.Contains(line.Tax.TaxClass);
            if (!current || !taxed)
                throw new RuleException(Invalid, $"The price or tax used for {line.Name} is not one this shop set.");
            if (await ExpectedAsync(scope, sale, line, prices, at, ct) != line.Tax)
                throw new RuleException("INVALID_TOTALS", $"The tax on {line.Name} does not add up.");
        }
        if (SaleTotals.Of(sale.Lines.Select(l => l.Tax)) != sale.Totals)
            throw new RuleException("INVALID_TOTALS", "The sale total does not match its lines.");
    }

    /// <summary>The listed price, or an override of exactly that price to a different one.</summary>
    private static bool UnitPriceMatches(SaleLine line, long listed) =>
        line.Override is { } changed
            ? changed.ListPrice == listed && line.Tax.UnitPrice != listed && line.Label?.Kind != LabelKinds.Price
            : line.Tax.UnitPrice == listed;

    private static async Task<TaxSnapshot> ExpectedAsync(
        CommandScope scope,
        SaleSnapshot sale,
        SaleLine line,
        Dictionary<Guid, Price> prices,
        DateTimeOffset at,
        CancellationToken ct
    )
    {
        var tax = line.Tax;
        var input = new TaxInput(
            tax.Rule,
            tax.On,
            tax.TaxClass,
            tax.PriceMode,
            tax.Registered,
            tax.UnitPrice,
            tax.QuantityThousandths
        );
        if (line.Label is not { } label)
            return Tax.Line(input, line.Discount);
        var mapping = await LabelAsync(scope, line, label, ct);
        if (label.Kind == LabelKinds.Weight)
            return Tax.Line(input, line.Discount);
        var original = prices.GetValueOrDefault(label.OriginalPriceId ?? Guid.Empty);
        var value = long.Parse(Scanning.Field(label.Code, mapping.Value), System.Globalization.CultureInfo.InvariantCulture);
        if (
            original is not { Amount: > 0 }
            || original.ProductId != line.ProductId
            || original.ValidFrom > at
            || (original.BranchId is not null && original.BranchId != sale.BranchId)
            || value <= 0
            || tax.PriceMode != PriceModes.Inclusive
        )
            throw InvalidLabel();
        var encoded = Money.MulRatio(value, Scanning.PowerOfTen(4 - mapping.Decimals), 1);
        var quantity = Money.MulRatio(encoded, 1_000, original.Amount);
        return quantity > 0
            ? Tax.FromGross(input, Money.MulRatio(encoded, tax.QuantityThousandths, quantity), line.Discount)
            : throw InvalidLabel();
    }

    private static async Task<LabelMapping> LabelAsync(CommandScope scope, SaleLine line, LineLabel label, CancellationToken ct)
    {
        if (
            label.Code.Length != 13
            || label.Code[0] != '2'
            || !label.Code.All(char.IsAsciiDigit)
            || !Scanning.ValidChecksum(label.Code)
        )
            throw InvalidLabel();
        var mapping = (await CatalogueReader.LabelMappingsAsync(scope.Db, scope.OrgId, ct)).FirstOrDefault(m =>
            m.Kind == label.Kind && label.Code.StartsWith(m.Prefix.ToString(), StringComparison.Ordinal)
        ) ?? throw InvalidLabel();
        var item = Scanning.Field(label.Code, mapping.Product);
        var known = await scope.Db.FirstAsync(
            $"SELECT true FROM product_barcode WHERE org_id = {scope.OrgId} AND product_id = {line.ProductId} AND code = {item}",
            r => r.GetBoolean(0),
            ct
        );
        return known ? mapping : throw InvalidLabel();
    }

    /// <summary>By id, not by date: a sale made last week may use a price that has since ended.</summary>
    private static async Task<Dictionary<Guid, Price>> PricesAsync(CommandScope scope, SaleSnapshot sale, CancellationToken ct)
    {
        var ids = sale.Lines.SelectMany(l => new[] { l.PriceId, l.Label?.OriginalPriceId ?? l.PriceId }).Distinct().ToArray();
        var rows = await scope.Db.QueryAsync(
            $"SELECT id, product_id, branch_id, amount, valid_from, valid_to FROM price WHERE org_id = {scope.OrgId} AND id = ANY({ids})",
            r => new Price(
                r.GetGuid(0),
                scope.OrgId,
                r.GetGuid(1),
                r.Maybe<Guid>(2),
                r.GetInt64(3),
                r.Time(4),
                r.Maybe<DateTimeOffset>(5)
            ),
            ct
        );
        return rows.ToDictionary(p => p.Id);
    }

    private static RuleException InvalidLabel() => new(Invalid, "A scale label on this sale is not one this shop uses.");
}
