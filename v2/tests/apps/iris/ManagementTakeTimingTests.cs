using Shopper.Contracts;
using Shopper.Sync;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

public sealed class ManagementTakeTimingTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Posting_uses_each_count_time_and_refuses_a_later_count_even_with_no_movement(bool newerCount)
    {
        await using var db = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(db);
        await db.RunAsync("UPDATE product SET archived_at=now() WHERE sku <> 'MILO-400'");
        await using var box = await Box.StartAsync(db);
        await using var till = await TestTill.EnrolAsync(box, db, shop);
        var cashier = await till.ReadyAsync("Yaw Boateng", "1357");
        using var client = new ShopClient(box.Address, new ServerTrust(null));
        var owner = await client.ManageAsync("ama@makola.test", "makola-owner", "");
        var branch = await db.OneAsync("SELECT id FROM branch LIMIT 1");
        var view = await client.DeskAsync("takes", "", "", 0, owner.Token);
        var fields = view.Actions.Single(x => x.Key == "start").Fields.ToDictionary(x => x.Key, x => x.Value);
        fields["branch"] = branch;
        fields["category"] = "";
        var takeId = Guid.CreateVersion7();
        await client.SubmitAsync(new DeskEdit("takes", "start", takeId, "", "", fields), owner.Token);
        var line = Assert.Single((await client.DeskAsync("sheet", "", "", 0, owner.Token)).Rows);
        await client.SubmitAsync(
            new DeskEdit("sheet", "count", Guid.CreateVersion7(), line.Id, line.Version, new() { ["quantity"] = "2" }),
            owner.Token
        );
        var product = Guid.Parse(await db.OneAsync("SELECT id FROM product WHERE sku='MILO-400'"));
        if (newerCount)
        {
            await till.Till.Stock.CountAsync(cashier, [(product, 0)]);
            await till.Till.SyncOnceAsync();
            Assert.Equal("0", await db.OneAsync("SELECT count(*) FROM stock_movement"));
        }
        else
        {
            await till.SellAsync(cashier, "6034000120024", 700000);
            await till.Till.SyncOnceAsync();
        }
        var take = (await client.DeskAsync("takes", "", "", 0, owner.Token)).Rows.Single(x => x.Id == takeId.ToString());
        var post = new DeskEdit("takes", "post", Guid.CreateVersion7(), take.Id, take.Version, new());
        if (newerCount)
        {
            var refusal = await Assert.ThrowsAsync<ServerRefused>(() => client.SubmitAsync(post, owner.Token));
            Assert.Equal("SUPERSEDED", refusal.Code);
            Assert.Equal("open", await db.OneAsync($"SELECT status FROM stock_take WHERE id='{takeId}'"));
            Assert.Equal("0", await db.OneAsync("SELECT count(*) FROM stock_movement"));
            Assert.Equal("0", await db.OneAsync($"SELECT count(*) FROM stock_document WHERE id='{takeId}'"));
            return;
        }
        await client.SubmitAsync(post, owner.Token);
        Assert.Equal("1000", await db.OneAsync("SELECT sum(quantity_thousandths) FROM stock_movement"));
        Assert.Equal("0", await db.OneAsync($"SELECT expected_thousandths FROM stock_take_line WHERE take_id='{takeId}'"));
        Assert.Equal("1", await db.OneAsync("SELECT count(*) FROM sale"));
    }
}
