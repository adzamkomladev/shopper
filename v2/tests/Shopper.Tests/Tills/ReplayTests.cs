using Microsoft.Data.Sqlite;
using Shopper.Application.Changes;
using Shopper.Contracts;
using Shopper.Desktop.Registers;
using Shopper.Tests.Support;

namespace Shopper.Tests.Tills;

public sealed class ReplayTests
{
    [Fact]
    public async Task The_last_sale_in_the_v1_queue_reaches_the_box_once_after_the_upgrade()
    {
        await using var database = await Database.CreateAsync();
        await using var box = await Box.StartAsync(database);
        using var older = new OlderProfile(box.Address);
        var folder = TestTill.NewFolder();
        using (var home = RegisterHome.Take(folder)!)
            Assert.True(OlderTill.MoveIn(home, older.Folder));
        await using var till = await TestTill.OpenAsync(folder);
        Assert.Equal("19", await database.OneAsync("SELECT count(*) FROM sale"));
        await till.Till.SyncOnceAsync();
        await till.RestartAsync();
        await till.Till.SyncOnceAsync();
        Assert.Equal("0", await till.OneAsync("SELECT count(*) FROM outbox"));
        Assert.Equal("20", await database.OneAsync("SELECT count(*) FROM sale"));
        Assert.Equal(
            Golden.Sales[^1].ContentHash,
            await database.OneAsync("SELECT content_hash FROM sale ORDER BY store_sequence DESC LIMIT 1")
        );
        Assert.Equal("0", await database.OneAsync("SELECT sum(amount) FROM journal_line"));
        Assert.Equal("20", await till.OneAsync("SELECT receipt_last_used FROM till_state"));
        Assert.Equal(
            await till.RowsAsync("SELECT sale_line_id, product_id, quantity_thousandths FROM stock_movement ORDER BY 1"),
            await database.RowsAsync(
                "SELECT concat_ws('|', sale_line_id, product_id, quantity_thousandths) FROM stock_movement WHERE reason = 'sale' ORDER BY 1"
            )
        );
    }

    [Fact]
    public async Task A_snapshot_catches_up_even_when_fifty_thousand_sales_follow_the_last_price_change()
    {
        await using var database = await Database.CreateAsync();
        var register = Shop.Register;
        await database.RunAsync("UPDATE store SET last_seq = 50021");
        var page = await ChangeFeed.PullAsync(database.Source, register.OrgId, register.StoreId, 20, 10, true, default);
        Assert.True(page.Snapshot);
        var snapshot = await Snapshots.BuildAsync(database.Source, register.OrgId, register.StoreId, default);
        Assert.Equal(page.Head, snapshot.Cursor);
        var next = await ChangeFeed.PullAsync(
            database.Source,
            register.OrgId,
            register.StoreId,
            long.Parse(snapshot.Cursor),
            10,
            true,
            default
        );
        Assert.False(next.Snapshot);
        Assert.Empty(next.Changes!);
    }

    [Fact]
    public async Task A_failed_snapshot_keeps_the_old_catalogue_and_cursor_together_then_restarts_and_catches_up()
    {
        await using var database = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        await using var till = await TestTill.EnrolAsync(box, database, shop);
        var manager = await till.ReadyAsync("Yaw Boateng", "1357");
        var basket = await till.Counter.ScanAsync(manager, WebCounter.Milo);
        var product = basket.Quote.Lines.Single().Line!.ProductId;
        var before = await till.OneAsync("SELECT pull_cursor FROM till_state");
        await database.RunAsync("UPDATE store SET last_seq = last_seq + 50001");
        await PriceAsync(710_000);
        await till.Till.Store.WriteAsync(db =>
            TestTill.Rows(
                db,
                """
                CREATE TEMP TRIGGER interrupt BEFORE UPDATE OF pull_cursor ON till_state
                BEGIN SELECT RAISE(ABORT, 'snapshot interrupted'); END;
                """
            )
        );
        var error = await Assert.ThrowsAsync<SqliteException>(() => till.Till.SyncOnceAsync());
        Assert.Contains("snapshot interrupted", error.Message);
        Assert.Equal(before, await till.OneAsync("SELECT pull_cursor FROM till_state"));
        Assert.Equal(689_000, await SeenAsync());

        await till.RestartAsync();
        await till.Till.SyncOnceAsync();
        Assert.Equal(710_000, await SeenAsync());
        Assert.Equal(
            await database.OneAsync("SELECT last_seq FROM store"),
            await till.OneAsync("SELECT pull_cursor FROM till_state")
        );
        // Live messages were never started. A feed page must still replay in order.
        await PriceAsync(720_000);
        await PriceAsync(730_000);
        await till.Till.SyncOnceAsync();
        Assert.Equal(730_000, await SeenAsync());
        Assert.Equal(
            await database.OneAsync("SELECT last_seq FROM store"),
            await till.OneAsync("SELECT pull_cursor FROM till_state")
        );
        Assert.Equal("2", await till.OneAsync("SELECT count(*) FROM till_audit WHERE command = 'till.sync.snapshot'"));

        Task PriceAsync(long amount) =>
            till.Till.Client.SetPriceAsync(product, new SetPriceRequest(amount, "Delivery"), manager.Session.Token, default);
        async Task<long> SeenAsync() => (await till.Counter.ReadAsync(manager)).Quote.Lines.Single().Line!.Tax.UnitPrice;
    }
}
