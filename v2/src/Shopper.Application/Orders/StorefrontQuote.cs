using Npgsql;
using Shopper.Application.Catalogue;
using Shopper.Domain;
using Shopper.Domain.Catalogue;
using Shopper.Domain.Sales;
using Shopper.Persistence;

namespace Shopper.Application.Orders;

/// <summary>One product a shopper wants, in thousandths of its unit.</summary>
public sealed record BasketItem(Guid ProductId, long Quantity);

/// <param name="Key">Names this one checkout. Whoever holds it can place, read and cancel its order; it changes with the basket.</param>
public sealed record ShopBasket(Guid? Branch, Guid Key, IReadOnlyList<BasketItem> Items);

/// <param name="Problem">Why it is kept out of the total, or null when it can be ordered.</param>
public sealed record StoreLine(Guid ProductId, string Name, string Unit, long Quantity, long Price, long Gross, string? Problem);

/// <param name="DeliveryFee">Null when the branch does not deliver.</param>
public sealed record StoreQuote(IReadOnlyList<StoreLine> Lines, long Total, long? DeliveryFee)
{
    public long DeliveredTotal => Money.Sum([Total, DeliveryFee ?? 0]);
    public bool Ready => Lines.Count > 0 && Lines.All(l => l.Problem is null);

    /// <summary>What an order copies onto its lines. A page is never sent these.</summary>
    internal IReadOnlyList<SaleLine> Sold { get; init; } = [];
    internal TaxSnapshot? Delivery { get; init; }
}

/// <summary>A basket priced as a till at the branch would price it now.</summary>
public static class StorefrontQuote
{
    public static async Task<StoreQuote> ReadAsync(
        NpgsqlConnection db,
        Guid orgId,
        Guid branch,
        IReadOnlyList<BasketItem> items,
        DateTimeOffset now,
        CancellationToken ct
    )
    {
        var ids = items.Select(i => i.ProductId).ToArray();
        var refs = await CatalogueReader.ReferencesAsync(db, orgId, ids, ct);
        // Only what the shop shows online gets a name here: a guessed id reveals nothing.
        var stock = (
            await db.QueryAsync(
                $"""
                SELECT product_id, stock_available(org_id, {branch}, product_id, {now}) FROM catalogue_public
                WHERE org_id = {orgId} AND product_id = ANY({ids})
                """,
                r => (Id: r.GetGuid(0), Available: r.GetInt64(1)),
                ct
            )
        ).ToDictionary(r => r.Id, r => r.Available);
        var quote = Quoting.Basket(
            refs,
            branch,
            now,
            [.. items.Select(i => new DraftLine(Guid.CreateVersion7(), i.ProductId, i.Quantity))]
        );
        var lines = quote.Lines.Select(l => Line(l, stock)).ToList();
        var fee = await db.FirstAsync(
            $"SELECT delivery_fee FROM branch_fulfilment WHERE org_id = {orgId} AND branch_id = {branch} AND delivery",
            r => (long?)r.GetInt64(0),
            ct
        );
        var delivery = fee is { } amount ? DeliveryTax(refs, amount, now) : null;
        return new StoreQuote(lines, Money.Sum(lines.Where(l => l.Problem is null).Select(l => l.Gross)), delivery?.Gross)
        {
            Sold = [.. quote.Lines.Where(l => l.Line is not null).Select(l => l.Line!)],
            Delivery = delivery,
        };
    }

    private static StoreLine Line(QuotedLine quoted, Dictionary<Guid, long> stock)
    {
        var (id, quantity) = (quoted.Draft.ProductId, quoted.Draft.QuantityThousandths);
        if (quoted.Line is not { } line || !stock.TryGetValue(id, out var available) || available <= 0)
            return new StoreLine(
                id,
                stock.ContainsKey(id) ? quoted.Name : "Unavailable product",
                "each",
                quantity,
                0,
                0,
                "Not available at this branch now."
            );
        var problem =
            line.BaseUnit == "each" && quantity % Quantity.One != 0 ? "This is sold whole."
            : available < quantity ? "Not enough left. Choose a smaller quantity."
            : null;
        return new StoreLine(id, line.Name, line.BaseUnit, quantity, line.Tax.UnitPrice, line.Tax.Gross, problem);
    }

    /// <summary>The fee is what the shopper pays, so its tax is taken out of it, as on any standard-rated sale.</summary>
    private static TaxSnapshot? DeliveryTax(References refs, long fee, DateTimeOffset now)
    {
        var on = Accra.Day(now);
        // Without a rule nothing in the basket can be sold either, and each line already says so.
        if (refs.RuleOn(on) is not { } rule)
            return null;
        var input = new TaxInput(
            TaxRates.From(rule),
            on,
            TaxClasses.Standard,
            PriceModes.Inclusive,
            refs.RegisteredOn(on),
            fee,
            Quantity.One
        );
        return Tax.FromGross(input, fee, 0);
    }
}
