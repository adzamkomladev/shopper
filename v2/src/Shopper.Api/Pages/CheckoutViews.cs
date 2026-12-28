using Shopper.Application.Checkout;
using Shopper.Domain.Sales;

namespace Shopper.Api.Pages;

public sealed record BasketLine(
    Guid Id,
    string Name,
    string Unit,
    long Quantity,
    long UnitPrice,
    long Discount,
    long Total,
    string? Problem
);

/// <summary>The basket as the page shows it. Every figure is worked out here, including what cash rounds to.</summary>
public sealed record BasketView(
    Guid Id,
    int Revision,
    IReadOnlyList<BasketLine> Lines,
    long Tax,
    long Total,
    long CashDue,
    IReadOnlyList<long> CashChoices,
    bool Sellable
)
{
    private static readonly long[] Notes = [5, 10, 20, 50, 100, 200];

    public static BasketView Of(Basket basket, Quote quote, string rounding)
    {
        var due = Settlement.Of(quote.Totals.Gross, [], rounding, payingCash: true).Total;
        return new BasketView(
            basket.Id,
            basket.Revision,
            [.. quote.Lines.Select(Line)],
            quote.Totals.Levies,
            quote.Totals.Gross,
            due,
            [.. Choices(due)],
            quote.Sellable
        );
    }

    /// <summary>The exact amount, then what a customer is likely to hand over: the next whole amount in each note.</summary>
    private static IEnumerable<long> Choices(long due) =>
        due <= 0
            ? []
            : Notes
                .Select(note => note * Domain.Money.Cedi)
                .Select(note => (due + note - 1) / note * note)
                .Prepend(due)
                .Distinct()
                .Order()
                .Take(4);

    private static BasketLine Line(QuotedLine quoted) =>
        quoted.Line is { } line
            ? new BasketLine(
                line.Id,
                line.Name,
                line.BaseUnit,
                line.Tax.QuantityThousandths,
                line.Tax.UnitPrice,
                line.Discount,
                line.Tax.Gross,
                null
            )
            : new BasketLine(quoted.Draft.Id, quoted.Name, "each", quoted.Draft.QuantityThousandths, 0, 0, 0, quoted.Message);
}

public sealed record RegisterView(string Name, string Branch, string Code);

public sealed record BranchChoice(Guid Id, string Name);
