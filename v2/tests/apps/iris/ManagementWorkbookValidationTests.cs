using Shopper.Contracts;
using Shopper.Sync;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

public sealed class ManagementWorkbookValidationTests
{
    private const string Prefix = "data:application/vnd.openxmlformats-officedocument.spreadsheetml.sheet;base64,";

    [Fact]
    public async Task Shared_strings_are_read_and_unreadable_or_formula_workbooks_do_not_write()
    {
        await using var database = await Database.EmptyAsync();
        await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        using var client = new ShopClient(box.Address, new ServerTrust(null));
        var owner = await client.ManageAsync("ama@makola.test", "makola-owner", "");
        DeskEdit Request(string rows) => new("catalogue", "import", Guid.CreateVersion7(), "", "", new() { ["rows"] = rows });
        async Task<string> Sheet(string name) =>
            Prefix
            + Convert.ToBase64String(
                await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "fixtures", "office", name))
            );
        var shared = await client.SubmitAsync(Request(await Sheet("shared.xlsx")), owner.Token);
        Assert.Contains("1 to create", shared.Message, StringComparison.OrdinalIgnoreCase);
        foreach (var bad in new[] { Prefix + Convert.ToBase64String("not a ZIP"u8), await Sheet("formula.xlsx") })
            await Assert.ThrowsAsync<ServerRefused>(() => client.SubmitAsync(Request(bad), owner.Token));
        Assert.Equal("0", await database.OneAsync("SELECT count(*) FROM product WHERE sku='OFFICE-XLSX'"));
    }

    [Fact]
    public async Task Embedded_currency_marker_is_not_a_valid_price()
    {
        await using var database = await Database.EmptyAsync();
        await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        using var client = new ShopClient(box.Address, new ServerTrust(null));
        var owner = await client.ManageAsync("ama@makola.test", "makola-owner", "");
        var rows = "SKU,Name,Selling Price,Tax Class\nBAD-CURRENCY,Tea,1GHS2.50,standard";
        await Assert.ThrowsAsync<ServerRefused>(() =>
            client.SubmitAsync(
                new DeskEdit("catalogue", "import", Guid.CreateVersion7(), "", "", new() { ["rows"] = rows }),
                owner.Token
            )
        );
        Assert.Equal("0", await database.OneAsync("SELECT count(*) FROM product WHERE sku='BAD-CURRENCY'"));
    }

    [Fact]
    public async Task Invalid_barcode_is_rejected_without_writing_any_rows()
    {
        await using var database = await Database.EmptyAsync();
        await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        using var client = new ShopClient(box.Address, new ServerTrust(null));
        var owner = await client.ManageAsync("ama@makola.test", "makola-owner", "");
        var rows =
            "SKU,Name,Selling Price,Tax Class,Barcode\nGOOD-ROW,Tea,12.50,standard,4006381333931\nBAD-ROW,Coffee,3.00,standard,4006381333932";
        await Assert.ThrowsAsync<ServerRefused>(() =>
            client.SubmitAsync(
                new DeskEdit("catalogue", "import", Guid.CreateVersion7(), "", "", new() { ["rows"] = rows }),
                owner.Token
            )
        );
        Assert.Equal("0", await database.OneAsync("SELECT count(*) FROM product WHERE sku IN ('GOOD-ROW','BAD-ROW')"));
    }
}
