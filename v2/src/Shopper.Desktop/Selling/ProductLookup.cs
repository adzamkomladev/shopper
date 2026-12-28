using Microsoft.Data.Sqlite;
using Shopper.Desktop.Storage;
using Shopper.Domain.Catalogue;

namespace Shopper.Desktop.Selling;

/// <summary>The index a scan and a search use, kept in step with the products.</summary>
internal static class ProductLookup
{
    public static void Put(SqliteConnection db, Guid orgId, Product product)
    {
        db.Execute(
            $"INSERT INTO product_lookup (org_id, product_id, sku, name) VALUES ({orgId}, {product.Id}, {product.Sku}, {product.Name})"
        );
        db.Execute($"INSERT INTO product_search (rowid, name) VALUES (last_insert_rowid(), {product.Name})");
        foreach (var barcode in product.Barcodes)
            db.Execute(
                $"""
                INSERT OR REPLACE INTO product_barcode (org_id, code, product_id, quantity_thousandths)
                VALUES ({orgId}, {barcode.Code}, {product.Id}, {barcode.QuantityThousandths})
                """
            );
    }

    public static void Remove(SqliteConnection db, Guid orgId, Guid productId)
    {
        db.Execute(
            $"""
            DELETE FROM product_search
            WHERE rowid IN (SELECT rowid FROM product_lookup WHERE org_id = {orgId} AND product_id = {productId})
            """
        );
        db.Execute($"DELETE FROM product_barcode WHERE org_id = {orgId} AND product_id = {productId}");
        db.Execute($"DELETE FROM product_lookup WHERE org_id = {orgId} AND product_id = {productId}");
    }

    public static void Clear(SqliteConnection db, Guid orgId)
    {
        db.Execute($"DELETE FROM product_search WHERE rowid IN (SELECT rowid FROM product_lookup WHERE org_id = {orgId})");
        db.Execute($"DELETE FROM product_barcode WHERE org_id = {orgId}");
        db.Execute($"DELETE FROM product_lookup WHERE org_id = {orgId}");
    }
}
