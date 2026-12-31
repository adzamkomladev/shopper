using Shopper.Contracts;
using Shopper.Sync;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

public sealed class ManagementScheduledPriceTests
{
    [Fact]
    public async Task A_scheduled_price_becoming_effective_invalidates_an_open_shop_price_form()
    {
        await using var database = await Database.EmptyAsync();
        var (_, register) = await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        using var client = new ShopClient(box.Address, new ServerTrust(null));
        var owner = await client.ManageAsync("ama@makola.test", "makola-owner", "");
        var product = await database.OneAsync("SELECT id FROM product WHERE sku='MILO-400'");
        await database.RunAsync(
            $"INSERT INTO price(id,org_id,product_id,amount,valid_from,reason) VALUES ('{Guid.CreateVersion7()}','{register.Scope.OrgId}','{product}',135000,now() + interval '10 seconds','Scheduled')"
        );
        var old = Assert.Single((await client.DeskAsync("catalogue", "MILO-400", "", 0, owner.Token)).Rows);
        Assert.Equal(
            "1",
            await database.OneAsync(
                $"SELECT count(*) FROM price WHERE product_id='{product}' AND reason='Scheduled' AND valid_from>now()"
            )
        );
        Assert.Equal("2", await database.OneAsync($"SELECT count(*) FROM price WHERE product_id='{product}'"));
        var fields = old
            .Actions.Single(action => action.Key == "price")
            .Fields.ToDictionary(field => field.Key, field => field.Value);
        fields["amount"] = "14.00";
        fields["reason"] = "Owner edit";
        fields["start"] = "";
        await Task.Delay(TimeSpan.FromSeconds(11));
        Assert.Equal(
            "135000",
            await database.OneAsync(
                $"SELECT amount FROM price WHERE product_id='{product}' AND valid_from<=now() ORDER BY valid_from DESC,id DESC LIMIT 1"
            )
        );
        await Assert.ThrowsAsync<ServerRefused>(() =>
            client.SubmitAsync(
                new DeskEdit("catalogue", "price", Guid.CreateVersion7(), old.Id, old.Version, fields),
                owner.Token
            )
        );
        Assert.Equal("2", await database.OneAsync($"SELECT count(*) FROM price WHERE product_id='{product}'"));
        var fresh = Assert.Single((await client.DeskAsync("catalogue", "MILO-400", "", 0, owner.Token)).Rows);
        await client.SubmitAsync(
            new DeskEdit("catalogue", "price", Guid.CreateVersion7(), fresh.Id, fresh.Version, fields),
            owner.Token
        );
        Assert.Equal("3", await database.OneAsync($"SELECT count(*) FROM price WHERE product_id='{product}'"));
        Assert.Equal(
            "140000",
            await database.OneAsync(
                $"SELECT amount FROM price WHERE product_id='{product}' AND valid_from<=now() ORDER BY valid_from DESC,id DESC LIMIT 1"
            )
        );
    }
}
