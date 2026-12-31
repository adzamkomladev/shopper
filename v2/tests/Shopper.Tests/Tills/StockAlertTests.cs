using Shopper.Domain.Sales;
using Shopper.Tests.Support;

namespace Shopper.Tests.Tills;

public sealed class StockAlertTests
{
    [Fact]
    public async Task Sales_returns_counts_and_deliveries_share_one_open_alert_per_branch_product()
    {
        await using var database = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        await using var till = await TestTill.EnrolAsync(box, database, shop);
        var manager = await till.ReadyAsync("Yaw Boateng", "1357");
        var product = Guid.Parse(await database.OneAsync("SELECT id FROM product WHERE sku = 'MILO-400'"));
        var sale = await till.SellAsync(manager, WebCounter.Milo, 700_000);
        await till.Till.SyncOnceAsync();
        var alert = await database.OneAsync("SELECT id FROM stock_alert WHERE cleared_at IS NULL");
        Assert.Equal("negative|-1000|0", await OpenAsync());
        await database.RunAsync(
            $"""
            UPDATE stock_alert SET sent_at = now();
            INSERT INTO reorder_point (org_id, branch_id, product_id, level_thousandths)
            SELECT org_id, id, '{product}', 1000 FROM branch
            """
        );
        var found = await till.Till.Returns.OpenAsync(sale.Receipt!.SaleId);
        await till.Till.Returns.RefundAsync(
            manager,
            found,
            new(Guid.CreateVersion7(), [new(found.Sold.Sale.Lines.Single().Id, 1_000)], TenderKinds.Cash, "Dented")
        );
        await till.Till.SyncOnceAsync();
        Assert.Equal("low|0|1000", await OpenAsync());
        Assert.Equal(alert, await database.OneAsync("SELECT id FROM stock_alert WHERE sent_at IS NULL AND cleared_at IS NULL"));
        await till.Till.Stock.ReceiveAsync(manager, [(product, 2_000)]);
        await till.Till.SyncOnceAsync();
        Assert.Equal("0", await database.OneAsync("SELECT count(*) FROM stock_alert WHERE cleared_at IS NULL"));
        await till.Till.Stock.CountAsync(manager, [(product, 1_000)]);
        await till.Till.SyncOnceAsync();
        Assert.Equal("low|1000|1000", await OpenAsync());
        Assert.Equal("2", await database.OneAsync("SELECT count(*) FROM stock_alert"));

        Task<string> OpenAsync() =>
            database.OneAsync(
                "SELECT concat_ws('|', kind, on_hand_thousandths, level_thousandths) FROM stock_alert WHERE cleared_at IS NULL"
            );
    }
}
