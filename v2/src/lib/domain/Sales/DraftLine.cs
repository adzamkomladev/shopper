namespace Shopper.Domain.Sales;

/// <summary>One basket line as the cashier built it; prices and tax are worked out from the references at each quote.</summary>
public sealed record DraftLine(
    Guid Id,
    Guid ProductId,
    long QuantityThousandths,
    long Discount = 0,
    DraftLabel? Label = null,
    DraftOverride? Override = null
);

/// <summary>A scale label on the line. A price label keeps the gross it encodes, scaled when the quantity is edited.</summary>
public sealed record DraftLabel(string Kind, string Code, Guid? OriginalPriceId, long? Gross, long? OriginalQuantityThousandths);

public sealed record DraftOverride(long Price, string Reason, Guid? ApproverId);

/// <summary>A priced basket line, or the reason it can no longer be sold.</summary>
public sealed record QuotedLine(DraftLine Draft, SaleLine? Line, string? Error, string? Message)
{
    /// <summary>The name to show even when the line cannot be priced.</summary>
    public string Name { get; init; } = Line?.Name ?? "Unavailable product";
}

public sealed record Quote(IReadOnlyList<QuotedLine> Lines, SaleTotals Totals)
{
    public bool Sellable => Lines.Count > 0 && Lines.All(l => l.Line is not null);
}
