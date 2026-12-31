using Shopper.Desktop.Registers;
using Shopper.Desktop.Returns;
using Shopper.Domain;
using Shopper.Domain.Refunds;
using Shopper.Domain.Sales;
using Shopper.Tests.Support;

namespace Shopper.Tests.Tills;

/// <summary>Goods coming back to a native till: its own sales offline, any register's sales with the server.</summary>
public sealed class TillReturnTests
{
    private const string Milo = "6034000120024";
    private const string Tomatoes = "2000001012369";

    [Fact]
    public async Task A_sale_made_here_comes_back_offline_and_the_server_agrees_later()
    {
        await using var database = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        await using var till = await TestTill.EnrolAsync(box, database, shop);
        var efua = await till.ReadyAsync();
        var manager = await till.SignInAsync("Yaw Boateng", "1357");
        await box.KillAsync();
        var basket = await till.Counter.ScanAsync(efua, Milo);
        await till.Counter.SetQuantityAsync(efua, basket.Quote.Lines[0].Draft.Id, 2_000);
        var receipt = (await till.SellAsync(efua, Tomatoes, 2_000_000)).Receipt!;

        var listed = Assert.Single(await till.Till.Returns.ListAsync());
        Assert.Equal((receipt.Header.ReceiptNumber, 2, false), (listed.Receipt, listed.Lines, listed.Returned));
        var found = await till.Till.Returns.FindAsync(receipt.Header.ReceiptNumber!.ToLowerInvariant());
        Assert.True(found is { Here: true, NeedsManager: false });
        var milo = found.Sold.Sale.Lines.Single(l => l.Tax.QuantityThousandths == 2_000);
        var order = new ReturnOrder(Guid.CreateVersion7(), [new(milo.Id, 1_000)], TenderKinds.Cash, "Tin was dented");
        Assert.Equal(
            "QUANTITY_INVALID",
            await RefusedAsync(() => till.Till.Returns.PreviewAsync(efua, found, [new(milo.Id, 500)], order.Method))
        );
        var worth = await till.Till.Returns.PreviewAsync(efua, found, order.Lines, order.Method);
        var note = await till.Till.Returns.RefundAsync(efua, found, order);
        Assert.Equal((worth.Total, "refund", receipt.Header.ReceiptNumber), (note.Total, note.Kind, note.RefundOf));
        Assert.Equal(689_000, note.Total);
        // The screen still shows the sale as it was before that return.
        Assert.Equal(
            "SALE_CHANGED",
            await RefusedAsync(() => till.Till.Returns.RefundAsync(efua, found, order with { Id = Guid.CreateVersion7() }))
        );

        found = await till.Till.Returns.OpenAsync(found.Sold.Sale.Id);
        Assert.Equal(1_000, found.Sold.Left(milo));
        var rest = found.Sold.Sale.Lines.Select(l => new ReturnedLine(l.Id, found.Sold.Left(l))).ToList();
        var last = await till.Till.Returns.RefundAsync(
            efua,
            found,
            new(Guid.CreateVersion7(), rest, TenderKinds.Cash, "All back")
        );
        Assert.Equal(receipt.Total, note.Total + last.Total);
        var report = await till.Till.Shifts.ReportAsync(manager);
        Assert.Equal((2, receipt.Total), (report.Refunds.Count, report.Refunds.Total));
        Assert.Equal((receipt.Total, 2_000_000L), (report.Cash.Refunds, report.Cash.Expected));

        await box.StartAsync();
        await till.Till.SyncOnceAsync();
        Assert.Equal((0, 0), (till.Till.Status.Pending, till.Till.Status.Blocked));
        Assert.Equal("2", await database.OneAsync("SELECT count(*) FROM refund"));
        Assert.Equal("0", await database.OneAsync("SELECT sum(amount) FROM journal_line"));
        Assert.Equal("0", await till.OneAsync("SELECT sum(quantity_thousandths) FROM stock_movement"));
        Assert.True(Assert.Single(await till.Till.Returns.ListAsync()).Returned);
    }

    [Fact]
    public async Task An_old_sale_needs_a_managers_pin_which_works_offline_and_locks()
    {
        await using var database = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        await using var till = await TestTill.EnrolAsync(box, database, shop);
        var efua = await till.ReadyAsync();
        var receipt = (await till.SellAsync(efua, Milo, 700_000)).Receipt!;
        await box.KillAsync();
        await till.Till.Store.WriteAsync(db =>
            TestTill.Rows(
                db,
                """
                INSERT INTO till_setting (org_id, device_id, revision, payload, updated_at)
                SELECT org_id, device_id, 1, '{"requirePinForReturns":true}', '2026-01-01T00:00:00.000Z' FROM till_state
                """
            )
        );
        var found = await till.Till.Returns.OpenAsync(receipt.SaleId);
        Assert.True(found.NeedsManager);
        var line = found.Sold.Sale.Lines.Single();
        var order = new ReturnOrder(Guid.CreateVersion7(), [new(line.Id, 1_000)], TenderKinds.Cash, "Changed their mind");
        Assert.Equal("APPROVAL_REQUIRED", await RefusedAsync(() => till.Till.Returns.RefundAsync(efua, found, order)));

        var managers = await till.Till.Approvals.ManagersAsync("refund.approve");
        Assert.Equal(["Ama Owusu", "Yaw Boateng"], managers.Select(m => m.Name));
        var yaw = order with { ManagerId = managers[1].Id, Pin = "0000" };
        for (var guess = 0; guess < 4; guess++)
            Assert.Equal("APPROVAL_INVALID", await RefusedAsync(() => till.Till.Returns.RefundAsync(efua, found, yaw)));
        Assert.Equal("APPROVAL_LOCKED", await RefusedAsync(() => till.Till.Returns.RefundAsync(efua, found, yaw)));
        Assert.Equal(
            "APPROVAL_LOCKED",
            await RefusedAsync(() => till.Till.Returns.RefundAsync(efua, found, yaw with { Pin = "1357" }))
        );
        await till.Till.Returns.RefundAsync(efua, found, order with { ManagerId = managers[0].Id, Pin = "2468" });
        Assert.Equal(
            $"{managers[0].Id}|Changed their mind",
            await till.OneAsync("SELECT approver_id, reason FROM till_audit WHERE command = 'refund.record'")
        );
        Assert.NotEqual(0, (await till.Till.Store.ReadAsync(OlderTillTests.Verify)).Count);

        await box.StartAsync();
        await till.Till.SyncOnceAsync();
        Assert.Equal((0, 0), (till.Till.Status.Pending, till.Till.Status.Blocked));
        Assert.Equal(managers[0].Id.ToString(), await database.OneAsync("SELECT approver_id FROM refund"));
    }

    [Fact]
    public async Task Another_tills_sale_comes_back_once_even_when_both_tills_try()
    {
        await using var database = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        await using var first = await TestTill.EnrolAsync(box, database, shop, "Till 2");
        await using var second = await TestTill.EnrolAsync(box, database, shop, "Till 3");
        var efua = await first.ReadyAsync();
        var yaw = await second.ReadyAsync("Yaw Boateng", "1357");
        var receipt = (await first.SellAsync(efua, Milo, 700_000)).Receipt!;
        await first.Till.SyncOnceAsync();

        Assert.Equal("SALE_UNKNOWN", await RefusedAsync(() => second.Till.Returns.FindAsync("KTM-99-000001")));
        var here = await first.Till.Returns.OpenAsync(receipt.SaleId);
        var there = await second.Till.Returns.FindAsync(receipt.Header.ReceiptNumber!);
        Assert.False(there.Here);
        var back = new ReturnedLine(there.Sold.Sale.Lines.Single().Id, 1_000);
        var order = new ReturnOrder(Guid.CreateVersion7(), [back], TenderKinds.Cash, "Wrong size");
        await second.Till.Returns.RefundAsync(yaw, there, order);
        Assert.Equal("1", await database.OneAsync("SELECT count(*) FROM refund"));
        Assert.Equal("server|", await second.OneAsync("SELECT origin, iif(accepted_at IS NULL, 'waiting', '') FROM refund"));

        // Opened again, the first till hears that it already came back.
        here = await first.Till.Returns.OpenAsync(receipt.SaleId);
        Assert.Equal(0, here.Sold.Left(here.Sold.Sale.Lines.Single()));
        await box.KillAsync();
        Assert.Equal("OFFLINE", await RefusedAsync(() => second.Till.Returns.FindAsync(receipt.Header.ReceiptNumber!)));
    }

    private static async Task<string> RefusedAsync(Func<Task> attempt) => (await Assert.ThrowsAsync<RuleException>(attempt)).Code;
}
