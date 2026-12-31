using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Microsoft.Data.Sqlite;
using Shopper.Desktop.Storage;
using Shopper.Domain;
using Shopper.Domain.Catalogue;
using Shopper.Domain.Sales;

namespace Shopper.Desktop.Selling;

public sealed record FoundProduct(
    Guid Id,
    string Sku,
    string Name,
    string Unit,
    long? Price,
    string? MatchedBarcode = null,
    string PriceVersion = "",
    bool BranchPrice = false
);

/// <summary>
/// The products, prices and taxes this till sells from. Kept in memory between changes, so a scan does not read the whole
/// catalogue; only the store's thread uses it.
/// </summary>
public sealed class LocalCatalogue(Guid orgId, Guid branchId)
{
    private const int MostResults = 50;
    private (References References, IReadOnlyList<LabelMapping> Labels)? _held;

    /// <summary>Reads again after a sync changed something.</summary>
    public void Forget() => _held = null;

    public References References(SqliteConnection db) => Held(db).References;

    public DraftLine Resolve(SqliteConnection db, string code, DateTimeOffset at) =>
        Scanning.Resolve(References(db), Held(db).Labels, c => ByCode(db, c), branchId, code, at);

    /// <summary>
    /// An exact barcode, then an exact SKU, then every word of the name, the last one as far as it is typed. With nothing
    /// typed, the first products by name.
    /// </summary>
    public IReadOnlyList<FoundProduct> Search(SqliteConnection db, string typed, DateTimeOffset at)
    {
        var query = typed.Trim();
        var ids = db.Query($"SELECT product_id FROM product_barcode WHERE org_id = {orgId} AND code = {query}", r => r.Id(0));
        var exact = ids.FirstOrDefault();
        if (query.Length == 0)
            ids.AddRange(
                db.Query($"SELECT product_id FROM product_lookup WHERE org_id = {orgId} ORDER BY name LIMIT {MostResults}", r =>
                    r.Id(0)
                )
            );
        ids.AddRange(
            db.Query(
                $"SELECT product_id FROM product_lookup WHERE org_id = {orgId} AND sku = {query} COLLATE NOCASE LIMIT {MostResults}",
                r => r.Id(0)
            )
        );
        if (Words(query) is { Length: > 0 } words)
            ids.AddRange(
                db.Query(
                    $"""
                    SELECT p.product_id FROM product_search s JOIN product_lookup p ON p.rowid = s.rowid
                    WHERE product_search MATCH {words} AND p.org_id = {orgId} ORDER BY p.name, p.product_id LIMIT {MostResults}
                    """,
                    r => r.Id(0)
                )
            );
        var references = References(db);
        return
        [
            .. ids.Distinct()
                .Select(id => references.Products.GetValueOrDefault(id))
                .OfType<Product>()
                .Take(MostResults)
                .Select(p =>
                {
                    var current = references.PriceAt(p.Id, branchId, at);
                    return new FoundProduct(
                        p.Id,
                        p.Sku,
                        p.Name,
                        p.BaseUnit,
                        current?.Amount,
                        p.Id == exact ? query : null,
                        current?.Id.ToString() ?? "",
                        current?.BranchId != null
                    );
                }),
        ];
    }

    private (Guid, int)? ByCode(SqliteConnection db, string code) =>
        db.First($"SELECT product_id, quantity_thousandths FROM product_barcode WHERE org_id = {orgId} AND code = {code}", r =>
            ((Guid, int)?)(r.Id(0), r.GetInt32(1))
        );

    /// <summary>Each word becomes a quoted literal, so search operators in a name are plain text.</summary>
    private static string Words(string query)
    {
        var words = query.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(w => w.Any(char.IsLetterOrDigit)).ToList();
        return words.Count == 0 ? "" : string.Join(' ', words.Select(w => $"\"{w.Replace("\"", "\"\"")}\"")) + "*";
    }

    private (References References, IReadOnlyList<LabelMapping> Labels) Held(SqliteConnection db) =>
        _held ??= (
            new References(
                Rows(db, Entities.Product, DomainJson.Default.Product).ToDictionary(p => p.Id),
                Rows(db, Entities.Price, DomainJson.Default.Price).ToLookup(p => p.ProductId),
                Rows(db, Entities.TaxRule, DomainJson.Default.TaxRule),
                Rows(db, Entities.Settings, DomainJson.Default.OrgSettings).FirstOrDefault()
                    ?? new OrgSettings(orgId, Settlement.RoundToTenPesewas, PriceModes.Inclusive, new DateOnly(2020, 1, 1), null)
            ),
            Rows(db, Entities.Label, DomainJson.Default.LabelMapping)
        );

    private List<T> Rows<T>(SqliteConnection db, string entity, JsonTypeInfo<T> shape) =>
        db.Query($"SELECT payload FROM reference WHERE org_id = {orgId} AND entity = {entity}", r =>
            JsonSerializer.Deserialize(r.GetString(0), shape)!
        );
}

/// <summary>What the feed and the till's own table call each kind of row.</summary>
internal static class Entities
{
    public const string Product = "product";
    public const string Price = "price";
    public const string TaxRule = "tax-rule";
    public const string Label = "barcode-mapping";
    public const string Settings = "org-setting";
    public const string Customer = "customer";
}
