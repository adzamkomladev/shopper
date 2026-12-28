using System.Text.Json;
using System.Text.Json.Nodes;
using Shopper.Application.Catalogue;
using Shopper.Domain;
using Shopper.Domain.Sales;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Checkout;

/// <summary>What the browser asks to pay with. Change and rounding are worked out here.</summary>
public sealed record Payment(string Kind, long Amount, string? ApprovalCode = null, string? Last4 = null);

/// <summary>
/// Selling from a browser. It uses the native till's quoting, sale event and acceptance, so a browser sale and a till
/// sale differ only in which register made them.
/// </summary>
public sealed class BrowserCheckout(CommandRunner commands, string appVersion)
{
    public Task AddAsync(Cashier cashier, string code, CancellationToken ct) =>
        EditAsync(
            cashier,
            "basket.add",
            async (scope, lines) =>
            {
                var line = await ResolveAsync(scope, cashier, code.Trim(), ct);
                BasketRules.Add(lines, line);
                return new JsonObject { ["productId"] = line.ProductId.ToString() };
            },
            ct
        );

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
            ct
        );

    private Task EditAsync(
        Cashier cashier,
        string name,
        Func<CommandScope, List<DraftLine>, Task<JsonObject>> edit,
        CancellationToken ct
    ) =>
        commands.RunAsync(
            name,
            cashier.Register.Context(appVersion) with
            {
                ActorId = cashier.UserId,
            },
            async scope =>
            {
                var basket = await Basket.FindAsync(scope.Db, cashier, ct) ?? new Basket(Guid.CreateVersion7(), 0, []);
                var payload = await edit(scope, basket.Lines);
                var lines = JsonSerializer.SerializeToNode(basket.Lines, BasketJson.Default.ListDraftLine);
                await scope.Db.ExecuteAsync(
                    $"""
                    INSERT INTO register_basket (id, org_id, device_id, cashier_id, revision, lines)
                    VALUES ({basket.Id}, {scope.OrgId}, {cashier.Register.DeviceId}, {cashier.UserId}, {basket.Revision
                        + 1}, {lines})
                    ON CONFLICT (id) DO UPDATE SET revision = excluded.revision, lines = excluded.lines, updated_at = now()
                    """,
                    ct
                );
                return new Outcome<int>(
                    basket.Revision + 1,
                    new AuditDetails(payload) { Entity = "basket", EntityId = basket.Id }
                );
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
            SELECT b.code, b.product_id, b.quantity_thousandths FROM product_barcode b
            WHERE b.org_id = {scope.OrgId} AND b.code = ANY({codes})
            UNION ALL
            SELECT {code}, p.id, 1000 FROM product p
            WHERE p.org_id = {scope.OrgId} AND p.archived_at IS NULL AND (p.id::text = {code} OR upper(p.sku) = upper({code}))
            """,
            r => (Code: r.GetString(0), ProductId: r.GetGuid(1), Quantity: r.GetInt32(2)),
            ct
        );
        var refs = await CatalogueReader.ReferencesAsync(scope.Db, scope.OrgId, [.. found.Select(f => f.ProductId)], ct);
        var (branchId, now) = (cashier.Register.BranchId, DateTimeOffset.UtcNow);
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
