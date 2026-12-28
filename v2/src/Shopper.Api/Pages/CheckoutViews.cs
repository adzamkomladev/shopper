using Npgsql;
using Shopper.Application.Checkout;
using Shopper.Domain.Sales;
using Shopper.Persistence;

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
            LikelyCash.For(due),
            quote.Sellable
        );
    }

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

public sealed record BranchChoice(Guid Id, string Name)
{
    public static async Task<IReadOnlyList<BranchChoice>> AllAsync(NpgsqlDataSource source, Guid orgId, CancellationToken ct)
    {
        await using var db = await source.OpenConnectionAsync(ct);
        return await db.QueryAsync(
            $"SELECT id, name FROM branch WHERE org_id = {orgId} ORDER BY name, id",
            r => new BranchChoice(r.GetGuid(0), r.GetString(1)),
            ct
        );
    }
}
