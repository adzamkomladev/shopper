using System.Text.Json.Nodes;
using Shopper.Application.Catalogue;
using Shopper.Domain;
using Shopper.Domain.Sales;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Checkout;

/// <summary>
/// Selling from a browser. It uses the native till's quoting, sale event and acceptance, so a browser sale and a till
/// sale differ only in which register made them.
/// </summary>
public sealed class BrowserCheckout(CommandRunner commands, string appVersion)
{
    public async Task<Guid> AddAsync(Cashier cashier, string code, CancellationToken ct)
    {
        Guid touched = default;
        await EditAsync(
            cashier,
            "basket.add",
            async (scope, lines) =>
            {
                var line = await ResolveAsync(scope, cashier, code.Trim(), ct);
                touched = BasketRules.Add(lines, line);
                return new JsonObject { ["productId"] = line.ProductId.ToString() };
            },
            ct
        );
        return touched;
    }

    public Task SetQuantityAsync(Cashier cashier, Guid lineId, long thousandths, CancellationToken ct) =>
        EditAsync(
            cashier,
            "basket.quantity",
            async (scope, lines) =>
            {
                var units = await scope.Db.QueryAsync(
                    $"SELECT id, base_unit FROM product WHERE org_id = {scope.OrgId} AND id = ANY({lines.Select(l => l.ProductId).ToArray()})",
                    r => KeyValuePair.Create(r.GetGuid(0), r.GetString(1)),
                    ct
                );
                BasketRules.SetQuantity(lines, lineId, thousandths, new Dictionary<Guid, string>(units).GetValueOrDefault);
                return new JsonObject { ["lineId"] = lineId.ToString(), ["quantityThousandths"] = thousandths };
            },
            ct
        );

    public Task RemoveAsync(Cashier cashier, Guid lineId, CancellationToken ct) =>
        EditAsync(
            cashier,
            "basket.remove",
            (_, lines) =>
            {
                lines.RemoveAll(l => l.Id == lineId);
                return Task.FromResult(new JsonObject { ["lineId"] = lineId.ToString() });
            },
            ct
        );

    public Task ClearAsync(Cashier cashier, CancellationToken ct) =>
        EditAsync(
            cashier,
            "basket.clear",
            (_, lines) =>
            {
                var count = lines.Count;
                lines.Clear();
                return Task.FromResult(new JsonObject { ["lines"] = count });
            },
            ct,
            emptied: true
        );

    /// <summary>Items may be added after part of the money is in, as long as nothing already paid would be too much.</summary>
    private Task EditAsync(
        Cashier cashier,
        string name,
        Func<CommandScope, List<DraftLine>, Task<JsonObject>> edit,
        CancellationToken ct,
        bool emptied = false
    ) =>
        commands.RunAsync(
            name,
            cashier.Context(appVersion),
            async scope =>
            {
                var open = await OpenBasket.ReadAsync(scope.Db, cashier, ct);
                var (basket, paid) = (open.Basket, open.Tenders);
                var payload = await edit(scope, basket.Lines);
                if (paid.Count > 0)
                {
                    if (basket.Lines.Count == 0)
                        throw new RuleException("TENDER_ACTIVE", "Take the payments off before emptying the basket.");
                    var (quote, _) = await OpenBasket.PriceAsync(scope.Db, cashier, basket.Lines, ct);
                    if (Money.Sum(paid.Where(t => t.Kind != TenderKinds.Cash).Select(t => t.Amount)) > quote.Totals.Gross)
                        throw new RuleException("TENDER_ACTIVE", "More than that is already paid. Take a payment off first.");
                }
                // An emptied basket is the next customer's.
                await (basket with { Tenders = paid, CustomerId = emptied ? null : basket.CustomerId }).SaveAsync(
                    scope,
                    cashier,
                    ct
                );
                return new Outcome<int>(basket.Revision + 1, basket.Audit(payload));
            },
            ct
        );

    /// <summary>A product id from the search list, a barcode, a SKU, or a scale label.</summary>
    private static async Task<DraftLine> ResolveAsync(CommandScope scope, Cashier cashier, string code, CancellationToken ct)
    {
        var mappings = await CatalogueReader.LabelMappingsAsync(scope.Db, scope.OrgId, ct);
        var items = mappings.Where(_ => code.Length == 13).Select(m => Scanning.Field(code, m.Product));
        string[] codes = [code, .. items];
        var found = await scope.Db.QueryAsync(
            $"""
            WITH matches AS (
              SELECT code, product_id, quantity_thousandths FROM product_barcode
              WHERE org_id = {scope.OrgId} AND code = ANY({codes})
            )
            SELECT code, product_id, quantity_thousandths FROM matches
            UNION ALL
            SELECT {code}, p.id, 1000 FROM product p
            WHERE NOT EXISTS (SELECT FROM matches WHERE code = {code})
              AND p.org_id = {scope.OrgId} AND p.archived_at IS NULL AND (p.id::text = {code} OR upper(p.sku) = upper({code}))
            """,
            r => (Code: r.GetString(0), ProductId: r.GetGuid(1), Quantity: r.GetInt32(2)),
            ct
        );
        var (branchId, now) = (cashier.Register.BranchId, DateTimeOffset.UtcNow);
        // Enter may precede the suggestions. Resolve a typed name in the same queued
        // change as a barcode, so a following scan cannot overtake the first one.
        if (found.Count == 0 && code.Any(char.IsLetter) && !Guid.TryParse(code, out _))
        {
            var named = await ProductList.NamedAsync(scope.Db, scope.OrgId, code, ct);
            if (named.Count > 1)
                throw new RuleException("PRODUCT_AMBIGUOUS", $"Several products match “{code}”. Type it again and choose one.");
            if (named is [var only])
                found.Add((code, only, 1000));
        }
        var refs = await CatalogueReader.ReferencesAsync(scope.Db, scope.OrgId, [.. found.Select(f => f.ProductId)], ct);
        var line = Scanning.Resolve(
            refs,
            mappings,
            c => found.Where(f => f.Code == c).Select(f => ((Guid, int)?)(f.ProductId, f.Quantity)).FirstOrDefault(),
            branchId,
            code,
            now
        );
        // Refuses what cannot be sold before it reaches the basket.
        Quoting.Line(refs, branchId, now, line);
        return line;
    }
}
