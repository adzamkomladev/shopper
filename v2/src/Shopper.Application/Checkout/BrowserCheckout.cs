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
    private const long LargestQuantity = 100_000_000;

    public Task AddAsync(Cashier cashier, string code, CancellationToken ct) =>
        EditAsync(
            cashier,
            "basket.add",
            async (scope, lines) =>
            {
                var line = await ResolveAsync(scope, cashier, code.Trim(), ct);
                // Another of the same thing raises its quantity; a scale label is always its own line.
                var same = line.Label is null
                    ? lines.FindIndex(l => l.ProductId == line.ProductId && l is { Label: null, Override: null })
                    : -1;
                if (same < 0)
                    lines.Add(line);
                else
                    lines[same] = lines[same] with
                    {
                        QuantityThousandths = Within(lines[same].QuantityThousandths + line.QuantityThousandths),
                    };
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
                var at = lines.FindIndex(l => l.Id == lineId);
                if (at < 0)
                    throw new RuleException("LINE_UNKNOWN", "That line is no longer in the basket.");
                var unit = await scope.Db.FirstAsync(
                    $"SELECT base_unit FROM product WHERE org_id = {scope.OrgId} AND id = {lines[at].ProductId}",
                    r => r.GetString(0),
                    ct
                );
                if (unit == "each" && thousandths % 1_000 != 0)
                    throw new RuleException("QUANTITY_INVALID", "This is sold whole. Enter 1, 2, 3…");
                lines[at] = lines[at] with { QuantityThousandths = Within(thousandths) };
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

    private static long Within(long thousandths) =>
        thousandths is > 0 and <= LargestQuantity
            ? thousandths
            : throw new RuleException("QUANTITY_INVALID", "Enter a quantity between 0.001 and 100,000.");
}
