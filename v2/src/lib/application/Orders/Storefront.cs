using Npgsql;
using Shopper.Application.Catalogue;
using Shopper.Persistence;

namespace Shopper.Application.Orders;

public sealed record StoreBranch(Guid Id, string Name);

public sealed record StoreCategory(Guid Id, string Name);

public sealed record StoreProduct(Guid Id, string Name, string Unit, long Price, Guid? Image = null);

/// <param name="Price">Null while the product has no price at the branch.</param>
public sealed record StoreItem(
    Guid Id,
    string Name,
    string Sku,
    string Unit,
    Guid? CategoryId,
    string? Category,
    long? Price,
    bool Available,
    Guid? Image = null
);

public sealed record StoreQuery(string Search, Guid? Category, int Page);

public sealed record StoreList(List<StoreProduct> Products, int Page, int Pages, int Total);

/// <summary>
/// All that anyone may read of a shop's catalogue: what it marked visible online, at the till's price at that branch now.
/// How many are left is not said.
/// </summary>
public static class Storefront
{
    private const int PageSize = 24;

    /// <summary>As in v1, the shop's code ignores case.</summary>
    public static Task<(Guid OrgId, string Slug, string Name)?> FindAsync(
        NpgsqlConnection db,
        string slug,
        CancellationToken ct
    ) =>
        db.FirstAsync(
            $"SELECT id, slug, name FROM org WHERE slug = {slug.Trim().ToLowerInvariant()}",
            r => ((Guid, string, string)?)(r.GetGuid(0), r.GetString(1), r.GetString(2)),
            ct
        );

    /// <summary>The first is where a shopper starts.</summary>
    public static Task<List<StoreBranch>> BranchesAsync(NpgsqlConnection db, Guid orgId, CancellationToken ct) =>
        db.QueryAsync(
            $"SELECT id, name FROM branch WHERE org_id = {orgId} ORDER BY created_at, id",
            r => new StoreBranch(r.GetGuid(0), r.GetString(1)),
            ct
        );

    public static Task<List<StoreCategory>> CategoriesAsync(NpgsqlConnection db, Guid orgId, CancellationToken ct) =>
        db.QueryAsync(
            $"""
            SELECT id, name FROM category WHERE org_id = {orgId}
              AND id IN (SELECT category_id FROM catalogue_public WHERE org_id = {orgId}) ORDER BY name
            """,
            r => new StoreCategory(r.GetGuid(0), r.GetString(1)),
            ct
        );

    public static async Task<StoreList> ListAsync(
        NpgsqlConnection db,
        Guid orgId,
        Guid branch,
        StoreQuery query,
        CancellationToken ct
    )
    {
        var (now, words) = (DateTimeOffset.UtcNow, SearchText.Words(query.Search));
        var page = Math.Clamp(query.Page, 1, 10_000);
        var rows = await db.QueryAsync(
            $"""
            WITH listed AS MATERIALIZED (
              SELECT p.product_id, p.name, p.base_unit, p.image_asset_id,(SELECT amount FROM price
                WHERE org_id = {orgId} AND product_id = p.product_id AND (branch_id = {branch} OR branch_id IS NULL)
                  AND valid_from <= {now} AND (valid_to IS NULL OR valid_to > {now})
                ORDER BY branch_id IS NOT NULL DESC, valid_from DESC, id DESC LIMIT 1) AS amount
              FROM catalogue_public p WHERE p.org_id = {orgId}
                AND ({query.Category}::uuid IS NULL OR p.category_id = {query.Category}::uuid)
                AND (p.name || ' ' || p.sku) ILIKE ALL({words}::text[])
                AND stock_available({orgId}, {branch}, p.product_id, {now}) > 0
            )
            SELECT product_id, name, base_unit, amount, (count(*) OVER ())::int,image_asset_id FROM listed WHERE amount IS NOT NULL
            ORDER BY name, product_id LIMIT {PageSize} OFFSET {(page - 1) * PageSize}
            """,
            r =>
                (
                    Product: new StoreProduct(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetInt64(3), r.Maybe<Guid>(5)),
                    Total: r.GetInt32(4)
                ),
            ct
        );
        var total = rows.Count > 0 ? rows[0].Total : 0;
        return new StoreList([.. rows.Select(r => r.Product)], page, Math.Max(1, (total + PageSize - 1) / PageSize), total);
    }

    public static Task<StoreItem?> ItemAsync(NpgsqlConnection db, Guid orgId, Guid branch, Guid id, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        return db.FirstAsync(
            $"""
            SELECT p.product_id, p.name, p.sku, p.base_unit, p.category_id, c.name, (SELECT amount FROM price
                WHERE org_id = {orgId} AND product_id = p.product_id AND (branch_id = {branch} OR branch_id IS NULL)
                  AND valid_from <= {now} AND (valid_to IS NULL OR valid_to > {now})
                ORDER BY branch_id IS NOT NULL DESC, valid_from DESC, id DESC LIMIT 1),
              stock_available({orgId}, {branch}, p.product_id, {now}) > 0,p.image_asset_id
            FROM catalogue_public p LEFT JOIN category c ON c.org_id = p.org_id AND c.id = p.category_id
            WHERE p.org_id = {orgId} AND p.product_id = {id}
            """,
            r => new StoreItem(
                r.GetGuid(0),
                r.GetString(1),
                r.GetString(2),
                r.GetString(3),
                r.Maybe<Guid>(4),
                r.Text(5),
                r.Maybe<long>(6),
                r.GetBoolean(7) && !r.IsDBNull(6),
                r.Maybe<Guid>(8)
            ),
            ct
        );
    }
}
