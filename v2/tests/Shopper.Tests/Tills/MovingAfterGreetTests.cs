using Shopper.Sync;
using Shopper.Tests.Support;

namespace Shopper.Tests.Tills;

public sealed class MovingAfterGreetTests
{
    [Fact]
    public async Task A_greeted_till_with_only_stock_queued_stops_on_a_moving_source()
    {
        await using var db = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(db);
        await using var box = await Box.StartAsync(db);
        await using var till = await TestTill.EnrolAsync(box, db, shop);
        var manager = await till.ReadyAsync("Yaw Boateng", "1357");
        var product = Guid.Parse(await db.OneAsync("SELECT id FROM product WHERE sku='MILO-400'"));
        await till.Till.Stock.ReceiveAsync(manager, [(product, 1000)], "Test supplier", "MOVE-TEST");
        Assert.Equal("1", await till.OneAsync("SELECT count(*) FROM stock_document WHERE accepted_at IS NULL"));
        var org = await db.OneAsync("SELECT id FROM org");
        await db.RunAsync(
            $"INSERT INTO cloud_move(org_id,status,cloud_url) VALUES('{org}','importing','https://destination.example.test')"
        );
        var change = await Assert.ThrowsAsync<ServerRefused>(() => till.Till.Client.ChangesAsync("", false));
        Assert.Equal(423, change.Status);
        Assert.Equal("MOVING", change.Code);
        var sync = await Assert.ThrowsAsync<ServerRefused>(() => till.Till.SyncOnceAsync());
        Assert.Equal(423, sync.Status);
        Assert.Equal("MOVING", sync.Code);
        Assert.Equal("0", await till.OneAsync("SELECT attempts FROM stock_document WHERE accepted_at IS NULL"));
        var retry = await Assert.ThrowsAsync<ServerRefused>(() => till.Till.SyncOnceAsync());
        Assert.Equal("MOVING", retry.Code);
        Assert.Contains("handover", retry.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("0", await till.OneAsync("SELECT attempts FROM stock_document WHERE accepted_at IS NULL"));
        Assert.Equal("1", await till.OneAsync("SELECT count(*) FROM stock_document WHERE accepted_at IS NULL"));
    }
}
