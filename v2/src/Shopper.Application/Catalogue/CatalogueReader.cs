using Npgsql;
using Shopper.Domain.Catalogue;
using Shopper.Persistence;

namespace Shopper.Application.Catalogue;

/// <summary>Reads the catalogue in the shape a quote needs, for the whole shop or only the products in a basket.</summary>
public static class CatalogueReader
{
    public static async Task<References> ReferencesAsync(
        NpgsqlConnection db,
        Guid orgId,
        IReadOnlyCollection<Guid> productIds,
        CancellationToken ct
    )
    {
        var products = await ProductsAsync(db, orgId, productIds, ct);
        var prices = await PricesAsync(db, orgId, null, productIds, ct);
        return new References(
            products.ToDictionary(p => p.Id),
            prices.ToLookup(p => p.ProductId),
            await TaxRulesAsync(db, orgId, ct),
            await SettingsAsync(db, orgId, ct)
        );
    }

    /// <param name="only">Limits the read to these products, archived ones included; null reads everything on sale.</param>
    public static async Task<List<Product>> ProductsAsync(
        NpgsqlConnection db,
        Guid orgId,
        IReadOnlyCollection<Guid>? only,
        CancellationToken ct
    )
    {
        var ids = only?.ToArray();
        var barcodes = (
            await db.QueryAsync(
                $"""
                SELECT product_id, code, quantity_thousandths FROM product_barcode
                WHERE org_id = {orgId} AND ({ids}::uuid[] IS NULL OR product_id = ANY({ids}::uuid[])) ORDER BY code
                """,
                r => (ProductId: r.GetGuid(0), Barcode: new Barcode(r.GetString(1), r.GetInt32(2))),
                ct
            )
        ).ToLookup(r => r.ProductId, r => r.Barcode);
        return await db.QueryAsync(
            $"""
            SELECT p.id, p.sku, p.name, p.base_unit, c.code, p.final_sale, p.archived_at FROM product p
            JOIN tax_class c ON c.org_id = p.org_id AND c.id = p.tax_class_id
            WHERE p.org_id = {orgId}
              AND (({ids}::uuid[] IS NULL AND p.archived_at IS NULL) OR p.id = ANY({ids}::uuid[]))
            """,
            r => new Product(
                r.GetGuid(0),
                orgId,
                r.GetString(1),
                r.GetString(2),
                r.GetString(3),
                r.GetString(4),
                r.GetBoolean(5),
                r.Maybe<DateTimeOffset>(6),
                [.. barcodes[r.GetGuid(0)]]
            ),
            ct
        );
    }

    /// <summary>Prices that have not ended, for one store's branches or for given products.</summary>
    public static Task<List<Price>> PricesAsync(
        NpgsqlConnection db,
        Guid orgId,
        Guid? storeId,
        IReadOnlyCollection<Guid>? only,
        CancellationToken ct
    )
    {
        var ids = only?.ToArray();
        return db.QueryAsync(
            $"""
            SELECT id, product_id, branch_id, amount, valid_from, valid_to FROM price
            WHERE org_id = {orgId} AND (valid_to IS NULL OR valid_to > now())
              AND ({ids}::uuid[] IS NULL OR product_id = ANY({ids}::uuid[]))
              AND ({storeId}::uuid IS NULL OR branch_id IS NULL
                OR branch_id IN (SELECT id FROM branch WHERE org_id = {orgId} AND store_id = {storeId}::uuid))
            """,
            r => new Price(
                r.GetGuid(0),
                orgId,
                r.GetGuid(1),
                r.Maybe<Guid>(2),
                r.GetInt64(3),
                r.Time(4),
                r.Maybe<DateTimeOffset>(5)
            ),
            ct
        );
    }

    public static Task<List<TaxRule>> TaxRulesAsync(NpgsqlConnection db, Guid orgId, CancellationToken ct) =>
        db.QueryAsync(
            $"SELECT id, effective_from, vat_bps, nhil_bps, getfund_bps, covid_bps, source FROM tax_rule WHERE org_id = {orgId}",
            r => new TaxRule(
                r.GetGuid(0),
                orgId,
                r.GetFieldValue<DateOnly>(1),
                r.GetInt32(2),
                r.GetInt32(3),
                r.GetInt32(4),
                r.GetInt32(5),
                r.GetString(6)
            ),
            ct
        );

    public static async Task<OrgSettings> SettingsAsync(NpgsqlConnection db, Guid orgId, CancellationToken ct) =>
        (
            await db.FirstAsync(
                $"SELECT cash_rounding, price_mode, vat_registered_from, tin FROM org WHERE id = {orgId}",
                r => new OrgSettings(orgId, r.GetString(0), r.GetString(1), r.Maybe<DateOnly>(2), r.Text(3)),
                ct
            )
        )!;

    public static Task<List<LabelMapping>> LabelMappingsAsync(NpgsqlConnection db, Guid orgId, CancellationToken ct) =>
        db.QueryAsync(
            $"""
            SELECT id, prefix, product_start, product_length, value_start, value_length, kind, decimals, unit
            FROM barcode_mapping WHERE org_id = {orgId} ORDER BY prefix
            """,
            r => new LabelMapping(
                r.GetGuid(0),
                r.GetInt32(1),
                new LabelField(r.GetInt32(2), r.GetInt32(3)),
                new LabelField(r.GetInt32(4), r.GetInt32(5)),
                r.GetString(6),
                r.GetInt32(7),
                r.Text(8)
            ),
            ct
        );
}
