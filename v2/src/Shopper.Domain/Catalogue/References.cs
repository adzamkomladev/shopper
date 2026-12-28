namespace Shopper.Domain.Catalogue;

public static class TaxClasses
{
    public const string Standard = "standard";
    public const string ZeroRated = "zero-rated";
    public const string Exempt = "exempt";
}

public static class PriceModes
{
    public const string Inclusive = "inclusive";
    public const string Exclusive = "exclusive";
}

public sealed record Barcode(string Code, int QuantityThousandths);

public sealed record Product(
    Guid Id,
    Guid OrgId,
    string Sku,
    string Name,
    string BaseUnit,
    string TaxClass,
    bool FinalSale,
    DateTimeOffset? ArchivedAt,
    IReadOnlyList<Barcode> Barcodes
);

public sealed record Price(
    Guid Id,
    Guid OrgId,
    Guid ProductId,
    Guid? BranchId,
    long Amount,
    DateTimeOffset ValidFrom,
    DateTimeOffset? ValidTo
);

public sealed record TaxRule(
    Guid Id,
    Guid OrgId,
    DateOnly EffectiveFrom,
    int VatBps,
    int NhilBps,
    int GetfundBps,
    int CovidBps,
    string Source
);

/// <summary>The organization's settings a till needs offline: one row per organization, keyed by its id.</summary>
public sealed record OrgSettings(Guid Id, string CashRounding, string PriceMode, DateOnly? VatRegisteredFrom, string? Tin);

/// <summary>How a scale label (EAN-13 starting with 2) encodes its product and its weight or price.</summary>
public sealed record LabelMapping(
    Guid Id,
    int Prefix,
    LabelField Product,
    LabelField Value,
    string Kind,
    int Decimals,
    string? Unit = null
);

public sealed record LabelField(int Start, int Length);

/// <summary>Everything a quote reads, loaded once so a sale prices every line from one snapshot.</summary>
public sealed record References(
    IReadOnlyDictionary<Guid, Product> Products,
    ILookup<Guid, Price> Prices,
    IReadOnlyList<TaxRule> TaxRules,
    OrgSettings Settings
)
{
    /// <summary>A branch price beats the organization's, then the latest start wins.</summary>
    public Price? PriceAt(Guid productId, Guid branchId, DateTimeOffset at) =>
        Prices[productId]
            .Where(p =>
                (p.BranchId == branchId || p.BranchId is null) && p.ValidFrom <= at && (p.ValidTo is null || p.ValidTo > at)
            )
            .OrderByDescending(p => p.BranchId is not null)
            .ThenByDescending(p => p.ValidFrom)
            .ThenByDescending(p => p.Id.ToString("D"), StringComparer.Ordinal)
            .FirstOrDefault();

    public TaxRule? RuleOn(DateOnly day) =>
        TaxRules
            .Where(r => r.EffectiveFrom <= day)
            .OrderByDescending(r => r.EffectiveFrom)
            .ThenByDescending(r => r.Id.ToString("D"), StringComparer.Ordinal)
            .FirstOrDefault();

    public bool RegisteredOn(DateOnly day) => Settings.VatRegisteredFrom is { } from && from <= day;
}
