using Shopper.Contracts;
using Shopper.Sync;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

public sealed class ManagementPriceTests
{
    [Fact]
    public async Task Owner_prices_a_product_once_and_cannot_overwrite_a_stale_draft()
    {
        await using var database = await Database.EmptyAsync();
        await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        using var client = new ShopClient(box.Address, new ServerTrust(null));
        var owner = await client.ManageAsync("ama@makola.test", "makola-owner", "");
        var view = await client.DeskAsync("catalogue", "", "", 0, owner.Token);
        var add = Assert.Single(view.Actions, action => action.Key == "add");
        var fields = add.Fields.ToDictionary(field => field.Key, field => field.Value);
        fields["sku"] = "DAY4-PRICE";
        fields["name"] = "Day 4 priced product";
        fields["price"] = "12.50";
        fields["barcode"] = "";
        await client.SubmitAsync(new DeskEdit("catalogue", "add", Guid.CreateVersion7(), "", "", fields), owner.Token);
        var row = Assert.Single((await client.DeskAsync("catalogue", "DAY4-PRICE", "", 0, owner.Token)).Rows);
        var price = Assert.Single(row.Actions, action => action.Key == "price");
        fields = price.Fields.ToDictionary(field => field.Key, field => field.Value);
        fields["amount"] = "13.00";
        fields["reason"] = "New price";
        fields["start"] = "";
        var change = new DeskEdit("catalogue", "price", Guid.CreateVersion7(), row.Id, row.Version, fields);
        await client.SubmitAsync(change, owner.Token);
        await client.SubmitAsync(change, owner.Token);
        Assert.Equal(
            "125000,130000",
            await database.OneAsync(
                $"SELECT string_agg(amount::text,',' ORDER BY valid_from,id) FROM price WHERE product_id='{row.Id}'"
            )
        );
        fields["amount"] = "14.00";
        await Assert.ThrowsAsync<ServerRefused>(() =>
            client.SubmitAsync(
                new DeskEdit("catalogue", "price", Guid.CreateVersion7(), row.Id, row.Version, fields),
                owner.Token
            )
        );
        Assert.Equal("2", await database.OneAsync($"SELECT count(*) FROM price WHERE product_id='{row.Id}'"));
    }
}
