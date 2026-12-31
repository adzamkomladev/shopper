using Shopper.Contracts;
using Shopper.Sync;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

public sealed class ManagementImportReferenceTests
{
    [Fact]
    public async Task Renaming_a_supplier_after_preview_invalidates_the_batch_without_recreating_it()
    {
        await using var database = await Database.EmptyAsync();
        await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        using var client = new ShopClient(box.Address, new ServerTrust(null));
        var owner = await client.ManageAsync("ama@makola.test", "makola-owner", "");
        var supplier = Guid.CreateVersion7();
        await client.SubmitAsync(
            new DeskEdit(
                "suppliers",
                "add",
                supplier,
                "",
                "",
                new()
                {
                    ["name"] = "Preview supplier",
                    ["phone"] = "",
                    ["email"] = "",
                }
            ),
            owner.Token
        );
        var rows = "SKU,Name,Selling Price,Tax Class,Supplier\nSTALE-REF,Tea,12.50,standard,Preview supplier";
        DeskEdit Import(string version) =>
            new("catalogue", "import", Guid.CreateVersion7(), "", version, new() { ["rows"] = rows });
        var preview = await client.SubmitAsync(Import(""), owner.Token);
        var row = Assert.Single((await client.DeskAsync("suppliers", "Preview supplier", "", 0, owner.Token)).Rows);
        await client.SubmitAsync(
            new DeskEdit(
                "suppliers",
                "edit",
                Guid.CreateVersion7(),
                row.Id,
                row.Version,
                new()
                {
                    ["name"] = "Renamed supplier",
                    ["phone"] = "",
                    ["email"] = "",
                }
            ),
            owner.Token
        );
        await Assert.ThrowsAsync<ServerRefused>(() => client.SubmitAsync(Import(preview.Preview!), owner.Token));
        Assert.Equal("0", await database.OneAsync("SELECT count(*) FROM supplier WHERE name='Preview supplier'"));
        Assert.Equal("0", await database.OneAsync("SELECT count(*) FROM product WHERE sku='STALE-REF'"));
        Assert.Equal(
            "1",
            await database.OneAsync($"SELECT count(*) FROM supplier WHERE id='{supplier}' AND name='Renamed supplier'")
        );
    }
}
