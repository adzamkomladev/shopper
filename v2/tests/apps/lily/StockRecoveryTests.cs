using Shopper.Desktop;
using Shopper.Desktop.Storage;
using Shopper.Desktop.Sync;
using Shopper.Domain.Sales;
using Shopper.Tests.Support;

namespace Shopper.Tests.Tills;

public sealed class StockRecoveryTests
{
    [Fact]
    public async Task As_in_v1_a_late_receipt_adds_to_the_other_tills_count_until_staff_recount()
    {
        await using var database = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        await using var till = await TestTill.EnrolAsync(box, database, shop);
        var manager = await till.ReadyAsync("Yaw Boateng", "1357");
        var product = Guid.Parse(await database.OneAsync("SELECT id FROM product LIMIT 1"));
        await till.Till.Stock.ReceiveAsync(manager, [(product, 2_500)]);
        await using var later = await TestTill.EnrolAsync(box, database, shop, "Till 3");
        var second = await later.ReadyAsync("Yaw Boateng", "1357");
        await later.Till.Stock.CountAsync(second, [(product, 4_000)]);
        await later.Till.SyncOnceAsync();
        await till.Till.SyncOnceAsync();
        await till.Till.SyncOnceAsync();
        Assert.Equal("6500", await database.OneAsync("SELECT sum(quantity_thousandths) FROM stock_movement"));
        await later.Till.Stock.CountAsync(second, [(product, 4_000)]);
        await later.Till.SyncOnceAsync();
        Assert.Equal("4000", await database.OneAsync("SELECT sum(quantity_thousandths) FROM stock_movement"));
    }

    [Fact]
    public async Task A_sale_queued_during_the_document_drain_goes_up_before_its_count()
    {
        await using var database = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        await using var till = await TestTill.EnrolAsync(box, database, shop);
        var manager = await till.ReadyAsync("Yaw Boateng", "1357");
        var product = Guid.Parse(await database.OneAsync("SELECT id FROM product WHERE sku = 'MILO-400'"));
        var register = till.Till.Register;
        var commands = new LocalCommands(till.Till.Store, register.OrgId, register.DeviceId, register.BranchId, Till.Version);
        var documents = new DocumentUploads(register, till.Till.Client, till.Till.Store, commands);
        await till.SellAsync(manager, WebCounter.Milo, 700_000);
        await till.Till.Stock.CountAsync(manager, [(product, 5_000)]);

        // The sales part of this exchange already finished before the cashier rang up the sale.
        await documents.RunAsync(default);
        Assert.Equal("queued", Assert.Single(await till.Till.Stock.ListAsync(manager)).Status);
        await till.Till.SyncOnceAsync();
        Assert.Equal("5000", await database.OneAsync("SELECT sum(quantity_thousandths) FROM stock_movement"));
    }

    [Fact]
    public async Task A_count_waits_for_a_refund_to_retry()
    {
        await using var database = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        await using var till = await TestTill.EnrolAsync(box, database, shop);
        var manager = await till.ReadyAsync("Yaw Boateng", "1357");
        await box.KillAsync();
        var sale = await till.SellAsync(manager, WebCounter.Milo, 700_000);
        var found = await till.Till.Returns.OpenAsync(sale.Receipt!.SaleId);
        var line = found.Sold.Sale.Lines.Single();
        await till.Till.Returns.RefundAsync(
            manager,
            found,
            new(Guid.CreateVersion7(), [new(line.Id, 1_000)], TenderKinds.Cash, "Dented")
        );
        await till.Till.Stock.CountAsync(manager, [(line.ProductId, 5_000)]);
        await till.Till.Store.WriteAsync(db => TestTill.Rows(db, "UPDATE refund SET next_attempt_at = 4102444800000"));
        await box.StartAsync();
        await till.Till.SyncOnceAsync();
        Assert.Equal("-1000", await database.OneAsync("SELECT sum(quantity_thousandths) FROM stock_movement"));
        Assert.Equal("queued", Assert.Single(await till.Till.Stock.ListAsync(manager)).Status);
        await till.Till.Store.WriteAsync(db => TestTill.Rows(db, "UPDATE refund SET next_attempt_at = NULL"));
        await till.Till.SyncOnceAsync();
        Assert.Equal("5000", await database.OneAsync("SELECT sum(quantity_thousandths) FROM stock_movement"));
        Assert.Equal("sent", Assert.Single(await till.Till.Stock.ListAsync(manager)).Status);
    }

    [Fact]
    public async Task A_newer_count_still_supersedes_an_old_one_even_when_it_moved_nothing()
    {
        await using var database = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        await using var till = await TestTill.EnrolAsync(box, database, shop);
        var manager = await till.ReadyAsync("Yaw Boateng", "1357");
        var product = Guid.Parse(await database.OneAsync("SELECT id FROM product LIMIT 1"));
        await till.Till.Stock.CountAsync(manager, [(product, 1_000)]);
        await using var later = await TestTill.EnrolAsync(box, database, shop, "Till 3");
        var second = await later.ReadyAsync("Yaw Boateng", "1357");
        await later.Till.Stock.CountAsync(second, [(product, 0)]);
        await later.Till.SyncOnceAsync();
        Assert.Equal("sent", Assert.Single(await later.Till.Stock.ListAsync(second)).Status);
        await till.Till.SyncOnceAsync();
        Assert.Equal("SUPERSEDED", Assert.Single(await till.Till.Stock.ListAsync(manager)).Code);
        Assert.Equal("0", await database.OneAsync("SELECT count(*) FROM stock_movement"));
    }

    [Fact]
    public async Task A_backup_between_sales_does_not_lose_goods_a_count_a_refund_or_an_account_payment()
    {
        await using var database = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        await using var till = await TestTill.EnrolAsync(box, database, shop);
        var manager = await till.ReadyAsync("Yaw Boateng", "1357");
        var sale = await till.SellAsync(manager, WebCounter.Milo, 700_000);
        await till.Till.SyncOnceAsync();
        await box.KillAsync();
        await database.BackUpAsync();
        await box.StartAsync();
        var found = await till.Till.Returns.OpenAsync(sale.Receipt!.SaleId);
        var line = found.Sold.Sale.Lines.Single();
        var product = line.ProductId;
        await till.Till.Returns.RefundAsync(
            manager,
            found,
            new(Guid.CreateVersion7(), [new(line.Id, 1_000)], TenderKinds.Cash, "Dented")
        );
        var esi = Assert.Single(await till.Till.Customers.FindAsync(manager, "0244111222"));
        await till.Till.Accounts.TakeAsync(manager, esi.Id, TenderKinds.Cash, 500_000);
        await till.Till.Stock.ReceiveAsync(manager, [(product, 2_500)]);
        await till.Till.Stock.CountAsync(manager, [(product, 2_000)]);
        await till.Till.SyncOnceAsync();
        Assert.Equal("2", await database.OneAsync("SELECT count(*) FROM stock_document"));
        await box.KillAsync();
        await database.RestoreAsync();
        Assert.Equal("0", await database.OneAsync("SELECT count(*) FROM stock_document"));
        await box.StartAsync();
        await till.RestartAsync();
        await till.Till.SyncOnceAsync();
        await till.Till.SyncOnceAsync();
        Assert.Equal("2", await database.OneAsync("SELECT count(*) FROM stock_document"));
        Assert.Equal("1", await database.OneAsync("SELECT count(*) FROM refund"));
        Assert.Equal("1", await database.OneAsync("SELECT count(*) FROM credit_entry"));
        Assert.Equal("1", await database.OneAsync("SELECT count(*) FROM sale"));
        Assert.Equal("2000", await database.OneAsync("SELECT sum(quantity_thousandths) FROM stock_movement"));
        Assert.Equal("0", await database.OneAsync("SELECT coalesce(sum(amount),0) FROM journal_line"));
        Assert.All(await till.Till.Stock.ListAsync(manager), row => Assert.Equal("sent", row.Status));
    }

    [Fact]
    public async Task A_refused_sale_explains_why_stock_is_still_queued()
    {
        await using var database = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        await using var till = await TestTill.EnrolAsync(box, database, shop);
        var manager = await till.ReadyAsync("Yaw Boateng", "1357");
        await till.SellAsync(manager, WebCounter.Milo, 700_000);
        await till.Till.Store.WriteAsync(db => TestTill.Rows(db, "UPDATE outbox SET blocked_reason = 'PAYMENT_MISSING'"));
        var product = Guid.Parse(await database.OneAsync("SELECT id FROM product LIMIT 1"));
        await till.Till.Stock.CountAsync(manager, [(product, 1_000)]);
        await till.Till.SyncOnceAsync();
        var count = Assert.Single(await till.Till.Stock.ListAsync(manager));
        Assert.Equal(("queued", "SALE_BLOCKED"), (count.Status, count.Code));
        Assert.Contains("PAYMENT_MISSING", count.Reason);
    }
}
