using Shopper.Contracts;
using Shopper.Sync;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

public sealed class ManagementClientTests
{
    [Fact]
    public async Task Owner_can_read_each_section_and_edit_catalogue_with_stale_drafts_refused()
    {
        await using var database = await Database.EmptyAsync();
        await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        using var client = new ShopClient(box.Address, new ServerTrust(null));
        var owner = await client.ManageAsync("ama@makola.test", "makola-owner", "");
        var desk = await client.DeskAsync("", "", "", 0, owner.Token);
        var expected = new[]
        {
            "catalogue",
            "suppliers",
            "stock",
            "records",
            "customers",
            "orders",
            "staff",
            "settings",
            "billing",
            "reports",
            "finance",
            "tax",
            "audit",
        };
        Assert.All(expected, section => Assert.Contains(desk.Sections, item => item.Value == section));
        foreach (var section in expected)
            Assert.Equal(section, (await client.DeskAsync(section, "", "", 0, owner.Token)).Section);

        var catalogue = await client.DeskAsync("catalogue", "", "", 0, owner.Token);
        var add = Assert.Single(catalogue.Actions, action => action.Key == "add");
        var values = add.Fields.ToDictionary(field => field.Key, field => field.Value);
        values["sku"] = "DAY4-MILK";
        values["name"] = "Day 4 milk";
        values["price"] = "12.50";
        values["barcode"] = "";
        var request = new DeskEdit("catalogue", "add", Guid.CreateVersion7(), "", "", values);
        await client.SubmitAsync(request, owner.Token);
        await client.SubmitAsync(request, owner.Token);
        Assert.Equal("1", await database.OneAsync("SELECT count(*) FROM product WHERE sku='DAY4-MILK'"));
        var fresh = await client.DeskAsync("catalogue", "DAY4-MILK", "", 0, owner.Token);
        var row = Assert.Single(fresh.Rows);
        var edit = Assert.Single(row.Actions, action => action.Key == "edit");
        var edited = edit.Fields.ToDictionary(field => field.Key, field => field.Value);
        edited["name"] = "Day 4 milk revised";
        await client.SubmitAsync(
            new DeskEdit("catalogue", "edit", Guid.CreateVersion7(), row.Id, row.Version, edited),
            owner.Token
        );
        edited["name"] = "Stale name";
        await Assert.ThrowsAsync<ServerRefused>(() =>
            client.SubmitAsync(new DeskEdit("catalogue", "edit", Guid.CreateVersion7(), row.Id, row.Version, edited), owner.Token)
        );
        Assert.Equal("Day 4 milk revised", await database.OneAsync("SELECT name FROM product WHERE sku='DAY4-MILK'"));
    }

    [Fact]
    public async Task Cashier_cannot_use_management_actions_after_password_sign_in()
    {
        await using var database = await Database.EmptyAsync();
        await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        using var client = new ShopClient(box.Address, new ServerTrust(null));
        var cashier = await client.ManageAsync("efua@makola.test", "makola-cashier", "");
        var view = await client.DeskAsync("", "", "", 0, cashier.Token);
        Assert.DoesNotContain(view.Sections, section => section.Value == "settings");
        await Assert.ThrowsAsync<ServerRefused>(() =>
            client.SubmitAsync(
                new DeskEdit("settings", "edit", Guid.CreateVersion7(), Guid.CreateVersion7().ToString(), "", new()),
                cashier.Token
            )
        );
    }
}
