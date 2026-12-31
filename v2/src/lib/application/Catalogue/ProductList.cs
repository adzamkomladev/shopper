using Npgsql;
using Shopper.Persistence;

namespace Shopper.Application.Catalogue;

/// <summary>One product as the price list shows it: what it costs now, and what it will cost next.</summary>
public sealed record ProductRow(
    Guid Id,
    string Sku,
    string Name,
    string Unit,
    string TaxClass,
    string? Barcode,
    long? Price,
    long? NextPrice,
    DateTimeOffset? NextFrom,
    string PriceVersion
);

public sealed record PriceChange(long Amount, DateTimeOffset From, string? Reason, string? By);

public static class ProductList
{
    public const int PageSize = 50;

    /// <summary>Matches every word against the name, or the whole text against the SKU or barcode.</summary>
    public static Task<List<ProductRow>> SearchAsync(
        NpgsqlConnection db,
        Guid orgId,
        Guid? branchId,
        string? search,
        int limit,
        CancellationToken ct
    ) => ReadAsync(db, orgId, branchId, null, search, limit, ct);

    public static async Task<ProductRow?> FindAsync(NpgsqlConnection db, Guid orgId, Guid productId, CancellationToken ct) =>
        (await ReadAsync(db, orgId, null, productId, null, 1, ct)).FirstOrDefault();

    /// <summary>
    /// Up to two products a typed name fits, to sell without showing a list. It never looks at SKUs, and a word with a digit
    /// must be a whole word of the name, so a code nobody registered cannot sell what it merely resembles.
    /// </summary>
    public static Task<List<Guid>> NamedAsync(NpgsqlConnection db, Guid orgId, string name, CancellationToken ct)
    {
        string[] numbered = [.. name.Split(' ').Where(w => w.Any(char.IsDigit)).Select(w => w.ToUpperInvariant())];
        return db.QueryAsync(
            $"""
            SELECT id FROM product WHERE org_id = {orgId} AND archived_at IS NULL AND name ILIKE ALL({SearchText.Words(name)})
              AND {numbered} <@ regexp_split_to_array(upper(name), '[\s,()]+') LIMIT 2
            """,
            r => r.GetGuid(0),
            ct
        );
    }

    private static Task<List<ProductRow>> ReadAsync(
        NpgsqlConnection db,
        Guid orgId,
        Guid? branchId,
        Guid? productId,
        string? search,
        int limit,
        CancellationToken ct
    )
    {
        var text = (search ?? "").Trim();
        var words = SearchText.Words(text);
        return db.QueryAsync(
            $"""
            SELECT p.id, p.sku, p.name, p.base_unit, c.code, coalesce(hit.code, b.code), now_price.amount, next.amount, next.valid_from, now_price.id FROM product p
            JOIN tax_class c ON c.org_id = p.org_id AND c.id = p.tax_class_id
            LEFT JOIN product_barcode hit ON hit.org_id=p.org_id AND hit.product_id=p.id AND hit.code={text}
            LEFT JOIN LATERAL (SELECT code FROM product_barcode WHERE org_id = p.org_id AND product_id = p.id
              ORDER BY code LIMIT 1) b ON true
            LEFT JOIN LATERAL (SELECT id,amount FROM price WHERE org_id = p.org_id AND product_id = p.id
              AND (branch_id IS NULL OR branch_id = {branchId}::uuid) AND valid_from <= now() AND (valid_to IS NULL OR valid_to > now())
              ORDER BY branch_id NULLS LAST, valid_from DESC, id DESC LIMIT 1) now_price ON true
            LEFT JOIN LATERAL (SELECT amount, valid_from FROM price WHERE org_id = p.org_id AND product_id = p.id
              AND (branch_id IS NULL OR branch_id = {branchId}::uuid) AND valid_from > now()
              ORDER BY valid_from, id DESC LIMIT 1) next ON true
            WHERE p.org_id = {orgId} AND p.archived_at IS NULL AND ({productId}::uuid IS NULL OR p.id = {productId}::uuid) AND ({words.Length
                == 0} OR p.name ILIKE ALL({words})
              OR upper(p.sku) LIKE upper({SearchText.Escape(text) + "%"})
              OR hit.id IS NOT NULL)
            ORDER BY (hit.id IS NOT NULL) DESC, (upper(p.sku) = upper({text})) DESC, p.name, p.id LIMIT {limit}
            """,
            r => new ProductRow(
                r.GetGuid(0),
                r.GetString(1),
                r.GetString(2),
                r.GetString(3),
                r.GetString(4),
                r.Text(5),
                r.Maybe<long>(6),
                r.Maybe<long>(7),
                r.Maybe<DateTimeOffset>(8),
                r.Maybe<Guid>(9)?.ToString() ?? ""
            ),
            ct
        );
    }

    /// <summary>The latest changes to one product's price, and who made each.</summary>
    public static Task<List<PriceChange>> HistoryAsync(NpgsqlConnection db, Guid orgId, Guid productId, CancellationToken ct) =>
        db.QueryAsync(
            $"""
            SELECT p.amount, p.valid_from, p.reason, u.name FROM price p
            LEFT JOIN audit_log a ON a.org_id = p.org_id AND a.entity = 'product' AND a.entity_id = p.product_id
              AND a.command = 'price.set' AND a.payload->>'priceId' = p.id::text
            LEFT JOIN "user" u ON u.org_id = a.org_id AND u.id = a.actor_id
            WHERE p.org_id = {orgId} AND p.product_id = {productId} ORDER BY p.valid_from DESC, p.id DESC LIMIT 8
            """,
            r => new PriceChange(r.GetInt64(0), r.Time(1), r.Text(2), r.Text(3)),
            ct
        );
}
