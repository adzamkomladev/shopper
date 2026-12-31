using Shopper.Domain.Refunds;
using Shopper.Domain.Sales;
using Shopper.Tests.Support;

namespace Shopper.Tests.Tills;

/// <summary>A box put back from an older backup: the tills still hold what it lost.</summary>
public sealed class RestoredBoxTests
{
    private const string Milo = "6034000120024";

    [Fact]
    public async Task Sales_refunds_and_account_payments_it_lost_come_back_once()
    {
        await using var database = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        await using var till = await TestTill.EnrolAsync(box, database, shop);
        var efua = await till.ReadyAsync();
        await box.KillAsync();
        await database.BackUpAsync();
        await box.StartAsync();
        var receipt = (await till.SellAsync(efua, Milo, 700_000)).Receipt!;
        var found = await till.Till.Returns.OpenAsync(receipt.SaleId);
        var all = new ReturnedLine(found.Sold.Sale.Lines.Single().Id, 1_000);
        await till.Till.Returns.RefundAsync(efua, found, new(Guid.CreateVersion7(), [all], TenderKinds.Cash, "Dented"));
        var esi = Assert.Single(await till.Till.Customers.FindAsync(efua, "0244111222"));
        await till.Till.Accounts.TakeAsync(efua, esi.Id, TenderKinds.Cash, 500_000);
        await till.Till.SyncOnceAsync();
        Assert.Equal("1|1|1|3", await HeldAsync());

        await box.KillAsync();
        await database.RestoreAsync();
        Assert.Equal("0|0|0|0", await HeldAsync());
        await box.StartAsync();
        await till.RestartAsync();
        await till.Till.SyncOnceAsync();
        Assert.Equal((0, 0), (till.Till.Status.Pending, till.Till.Status.Blocked));
        Assert.Equal("1|1|1|3", await HeldAsync());
        Assert.Equal("0", await database.OneAsync("SELECT sum(amount) FROM journal_line"));

        Task<string> HeldAsync() =>
            database.OneAsync(
                """
                SELECT concat_ws('|', (SELECT count(*) FROM sale), (SELECT count(*) FROM refund),
                  (SELECT count(*) FROM credit_entry), (SELECT count(*) FROM journal_entry))
                """
            );
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(true, false, true)]
    [InlineData(false, false, true)]
    public async Task Replaying_a_wallet_refund_after_restore_does_not_send_the_money_again(
        bool lostAnswer,
        bool lostStockOnly,
        bool lostRefundOnly = false
    )
    {
        using var provider = new FakePaystack();
        provider.Say("/charge", "success");
        provider.Say("/refund", "processed");
        await using var database = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database, provider.Address);
        await using var till = await TestTill.EnrolAsync(box, database, shop);
        var efua = await till.ReadyAsync();
        var manager = lostStockOnly ? await till.SignInAsync("Yaw Boateng", "1357") : null;
        var basket = await till.Counter.ScanAsync(efua, Milo);
        await till.Counter.AskMomoAsync(efua, basket, 689_000, "0241234567", "mtn");
        await Until.TrueAsync(async () => await database.OneAsync("SELECT status FROM payment") == "confirmed");
        await till.Till.SyncOnceAsync();
        var paid = await till.Counter.ReadAsync(efua);
        var receipt = (await till.Counter.PayAsync(efua, paid, null)).Receipt!;
        await till.Till.SyncOnceAsync();
        await box.KillAsync();
        await database.BackUpAsync();
        await box.StartAsync();

        var found = await till.Till.Returns.OpenAsync(receipt.SaleId);
        var all = new ReturnedLine(found.Sold.Sale.Lines.Single().Id, 1_000);
        if (manager is not null)
        {
            await till.Till.Stock.CountAsync(manager, [(found.Sold.Sale.Lines.Single().ProductId, 2_000)]);
            await till.Till.SyncOnceAsync();
        }
        await till.Till.Returns.RefundAsync(efua, found, new(Guid.CreateVersion7(), [all], TenderKinds.Momo, "Dented"));
        await Until.TrueAsync(() => Task.FromResult(provider.Asked.Any(a => a.Path == "/refund")));
        if (lostAnswer)
            await LoseAnswerAsync(till);
        if (manager is null && !lostRefundOnly)
            await till.SellAsync(efua, Milo, 700_000);
        await till.Till.SyncOnceAsync();

        await box.KillAsync();
        await database.RestoreAsync();
        await box.StartAsync();
        await till.RestartAsync();
        await till.Till.SyncOnceAsync();
        Assert.Equal((lostStockOnly ? 1 : 0, 0), (till.Till.Status.Pending, till.Till.Status.Blocked));
        if (manager is not null)
            Assert.Equal("queued", Assert.Single(await till.Till.Stock.ListAsync(manager)).Status);
        if (lostAnswer)
            await till.Till.Returns.ResumeAsync(efua, await till.Till.Returns.OpenAsync(receipt.SaleId));
        await till.Till.SyncOnceAsync();
        Assert.Equal((0, 0), (till.Till.Status.Pending, till.Till.Status.Blocked));
        if (manager is not null)
            Assert.Equal("3000", await database.OneAsync("SELECT sum(quantity_thousandths) FROM stock_movement"));
        Assert.Equal("manual", await database.OneAsync("SELECT status FROM payment_refund"));
        Assert.Single(provider.Asked, a => a.Path == "/refund");
    }

    /// <summary>One till gave back what the other sold. Its refund comes first, before the box knows the sale again.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_refund_waits_for_the_till_that_holds_its_sale(bool lostAnswer)
    {
        await using var database = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        await using var first = await TestTill.EnrolAsync(box, database, shop, "Till 2");
        await using var second = await TestTill.EnrolAsync(box, database, shop, "Till 3");
        var efua = await first.ReadyAsync();
        var yaw = await second.ReadyAsync("Yaw Boateng", "1357");
        await box.KillAsync();
        await database.BackUpAsync();
        await box.StartAsync();
        var receipt = (await first.SellAsync(efua, Milo, 700_000)).Receipt!;
        await second.SellAsync(yaw, Milo, 700_000);
        await first.Till.SyncOnceAsync();
        await second.Till.SyncOnceAsync();
        var found = await second.Till.Returns.FindAsync(receipt.Header.ReceiptNumber!);
        var all = new ReturnedLine(found.Sold.Sale.Lines.Single().Id, 1_000);
        await second.Till.Returns.RefundAsync(yaw, found, new(Guid.CreateVersion7(), [all], TenderKinds.Cash, "Dented"));
        if (lostAnswer)
            await LoseAnswerAsync(second);
        // Kept as an older till kept it, from before a sale could name a customer.
        await first.Till.Store.WriteAsync(db =>
            TestTill.Rows(db, "UPDATE local_sale SET payload = json_remove(payload, '$.customer', '$.discountApprovalId')")
        );

        await box.KillAsync();
        await database.RestoreAsync();
        await box.StartAsync();
        await second.RestartAsync();
        await second.Till.SyncOnceAsync();
        if (lostAnswer)
        {
            var waiting = await Assert.ThrowsAsync<Shopper.Domain.RuleException>(() =>
                second.Till.Returns.ResumeAsync(yaw, found)
            );
            Assert.Equal("REFUND_UNANSWERED", waiting.Code);
            Assert.Equal("1", await second.OneAsync("SELECT count(*) FROM refund_attempt WHERE restored = 1"));
        }
        else
            Assert.Equal((1, 0), (second.Till.Status.Pending, second.Till.Status.Blocked));
        await first.RestartAsync();
        await first.Till.SyncOnceAsync();
        Assert.Equal((0, 0), (first.Till.Status.Pending, first.Till.Status.Blocked));
        if (lostAnswer)
            await second.Till.Returns.ResumeAsync(yaw, await second.Till.Returns.FindAsync(receipt.Header.ReceiptNumber!));
        await Until.TrueAsync(async () =>
        {
            await second.Till.SyncOnceAsync();
            return second.Till.Status.Pending == 0;
        });
        Assert.Equal(
            "2|1",
            await database.OneAsync("SELECT (SELECT count(*) FROM sale) || '|' || (SELECT count(*) FROM refund)")
        );
        Assert.Equal("0", await database.OneAsync("SELECT sum(amount) FROM journal_line"));
    }

    // Recreate the local state just before the box's reply reached the till.
    private static Task LoseAnswerAsync(TestTill till) =>
        till.Till.Store.WriteAsync(db =>
            TestTill.Rows(
                db,
                """
                INSERT INTO refund_attempt (id, org_id, device_id, original_sale_id, payload, created_at)
                SELECT id, org_id, device_id, original_sale_id, payload, created_at FROM refund;
                DELETE FROM stock_movement WHERE refund_id IS NOT NULL;
                DELETE FROM refund;
                """
            )
        );
}
