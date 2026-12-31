namespace Shopper.Tests.Support;

internal static class PackLabels
{
    public static Task SeedAsync(Database db) =>
        db.RunAsync(
            """
            INSERT INTO product_barcode(org_id,product_id,code,quantity_thousandths)
            SELECT org_id,id,'TRAY-6',6000 FROM product WHERE sku='MILO-400';
            UPDATE product SET sku='MILO-400B' WHERE sku='COWBELL-400';
            """
        );
}
