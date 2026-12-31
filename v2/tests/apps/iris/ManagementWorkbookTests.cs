using Shopper.Contracts;
using Shopper.Sync;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

public sealed class ManagementWorkbookTests
{
    [Fact]
    public async Task Workbook_preview_and_commit_preserve_v1_columns_and_retry_once()
    {
        await using var database = await Database.EmptyAsync();
        var (_, register) = await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        using var client = new ShopClient(box.Address, new ServerTrust(null));
        var owner = await client.ManageAsync("ama@makola.test", "makola-owner", "");
        var bytes = await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "fixtures", "office", "catalogue.xlsx"));
        var rows =
            "data:application/vnd.openxmlformats-officedocument.spreadsheetml.sheet;base64," + Convert.ToBase64String(bytes);
        DeskEdit Request(string version) =>
            new("catalogue", "import", Guid.CreateVersion7(), "", version, new() { ["rows"] = rows });
        var preview = await client.SubmitAsync(Request(""), owner.Token);
        Assert.Contains("1 to create", preview.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("0", await database.OneAsync("SELECT count(*) FROM product WHERE sku='OFFICE-XLSX'"));
        var commit = Request(preview.Preview!);
        await client.SubmitAsync(commit, owner.Token);
        await client.SubmitAsync(commit, owner.Token);
        Assert.Equal("1", await database.OneAsync("SELECT count(*) FROM product WHERE sku='OFFICE-XLSX'"));
        Assert.Equal(
            "125000",
            await database.OneAsync("SELECT amount FROM price WHERE product_id=(SELECT id FROM product WHERE sku='OFFICE-XLSX')")
        );
        Assert.Equal("True", await database.OneAsync("SELECT online_visible FROM product WHERE sku='OFFICE-XLSX'"));
        Assert.Equal(
            "Workbook supplier",
            await database.OneAsync(
                "SELECT s.name FROM supplier s JOIN product p ON p.supplier_id=s.id AND p.org_id=s.org_id WHERE p.sku='OFFICE-XLSX'"
            )
        );
        Assert.Equal(
            "Tea",
            await database.OneAsync(
                "SELECT c.name FROM category c JOIN product p ON p.category_id=c.id AND p.org_id=c.org_id WHERE p.sku='OFFICE-XLSX'"
            )
        );
        Assert.Equal(
            "Groceries",
            await database.OneAsync(
                "SELECT parent.name FROM category parent JOIN category c ON c.parent_id=parent.id JOIN product p ON p.category_id=c.id WHERE p.sku='OFFICE-XLSX'"
            )
        );
        Assert.Equal(
            "1000,6000",
            await database.OneAsync(
                "SELECT string_agg(quantity_thousandths::text,',' ORDER BY quantity_thousandths) FROM product_barcode WHERE product_id=(SELECT id FROM product WHERE sku='OFFICE-XLSX')"
            )
        );
        var audit = string.Join(
            " ",
            await database.RowsAsync(
                $"SELECT payload::text FROM audit_log WHERE org_id='{register.Scope.OrgId}' AND command='management.change'"
            )
        );
        Assert.DoesNotContain("Workbook supplier", audit);
        Assert.DoesNotContain(rows, audit);
    }
}
