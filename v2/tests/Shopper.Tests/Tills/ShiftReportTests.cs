using System.Text.Json;
using System.Text.Json.Nodes;
using Shopper.Desktop.Registers;
using Shopper.Desktop.Selling;
using Shopper.Domain;
using Shopper.Domain.Access;
using Shopper.Domain.Sales;
using Shopper.Tests.Support;

namespace Shopper.Tests.Tills;

public sealed class ShiftReportTests
{
    [Fact]
    public async Task The_upgraded_register_matches_every_amount_of_the_v1_close_including_the_pending_sale()
    {
        using var older = new OlderProfile(new Uri("http://127.0.0.1:9"));
        var folder = TestTill.NewFolder();
        using (var home = RegisterHome.Take(folder)!)
            Assert.True(OlderTill.MoveIn(home, older.Folder));
        await using var till = await TestTill.OpenAsync(folder);
        var now = DateTimeOffset.UtcNow;
        var reader = new Cashier(
            new(
                Guid.CreateVersion7(),
                "proof",
                now.AddHours(-1),
                now.AddHours(1),
                [Permissions.ReadReports],
                "Manager",
                Golden.Id("cashierId"),
                "Reader"
            )
        );
        var report = await till.Till.Shifts.ReportAsync(reader);
        var expected = JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(Golden.Folder, "closing.json")))!;
        var actual = JsonSerializer.SerializeToNode(report, JsonSerializerOptions.Web)!.AsObject();
        foreach (var section in new[] { "sales", "refunds", "tenders", "cash", "account" })
            Assert.True(JsonNode.DeepEquals(expected[section], actual[section]), $"{section}: {actual[section]}");
        var counted = expected["declared"]!;
        var decision = report.Compare(
            (long)counted["cash"]!,
            (long)counted["card"]!,
            (long)counted["momo"]!,
            (long)expected["threshold"]!
        );
        Assert.True(
            JsonNode.DeepEquals(
                expected["variances"],
                JsonSerializer.SerializeToNode(decision.Variances, JsonSerializerOptions.Web)
            )
        );
        Assert.False(decision.ApprovalRequired);
        Assert.False(report.Compare(3_000_000, 703_500, 270_000, 1_500).ApprovalRequired);
        Assert.True(report.Compare(3_000_000, 703_500, 270_000, 1_499).ApprovalRequired);
        Assert.Equal("open", await till.OneAsync("SELECT status FROM shift"));
        Assert.Equal("1", await till.OneAsync("SELECT count(*) FROM outbox"));
    }

    [Fact]
    public async Task The_cashier_counts_blind_while_a_manager_can_account_for_change_credit_and_payments()
    {
        await using var database = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        await using var till = await TestTill.EnrolAsync(box, database, shop);
        var cashier = await till.ReadyAsync();
        var shifts = till.Till.Shifts;
        Assert.Equal("FORBIDDEN", (await Assert.ThrowsAsync<RuleException>(() => shifts.ReportAsync(cashier))).Code);
        var esi = Assert.Single(await till.Till.Customers.FindAsync(cashier, "0244111222"));
        await till.Counter.ScanAsync(cashier, WebCounter.Milo);
        var basket = await till.Counter.AttachAsync(cashier, esi.Id);
        var part = await till.Counter.PayOnAccountAsync(cashier, basket, TenderKinds.Credit, 400_000);
        var sale = await till.Counter.PayAsync(cashier, part.Basket, TestTill.Cash(300_000));
        await till.Till.SyncOnceAsync();
        await till.Till.Accounts.TakeAsync(cashier, esi.Id, TenderKinds.Cash, 150_000);
        await till.Till.Accounts.TakeAsync(cashier, esi.Id, TenderKinds.Momo, 100_000, "MP99.1a");
        await shifts.NoSaleAsync(cashier, "Check the drawer");
        var manager = await till.SignInAsync("Yaw Boateng", "1357");
        // An imported v1 movement from earlier in the shift.
        await till.Till.Store.WriteAsync(db =>
            TestTill.Rows(
                db,
                $"""
                INSERT INTO shift_movement (id, org_id, shift_id, kind, amount, actor_id, session_id, at)
                SELECT '{Guid.CreateVersion7()}', org_id, id, 'drop', 100000, opened_by, opened_session_id, opened_at
                FROM shift WHERE status = 'open'
                """
            )
        );
        await box.KillAsync();
        var report = await shifts.ReportAsync(manager);
        Assert.Equal(400_000, report.Account.Sales);
        Assert.Equal(150_000, report.Account.Payments.Cash);
        Assert.Equal(289_000, report.Cash.Sales);
        Assert.Equal(100_000, report.Cash.Drops);
        Assert.Equal(2_339_000, report.Cash.Expected);
        Assert.Equal(100_000, report.Account.Payments.Momo);
        Assert.Equal(0, report.Tenders.Single(t => t.Tender == TenderKinds.Momo).Expected);

        var found = await till.Till.Returns.OpenAsync(sale.Receipt!.SaleId);
        await till.Till.Returns.RefundAsync(
            manager,
            found,
            new(Guid.CreateVersion7(), [new(found.Sold.Sale.Lines.Single().Id, 1_000)], TenderKinds.Cash, "Dented")
        );
        var after = await shifts.ReportAsync(manager);
        Assert.Equal(400_000, after.Account.Refunds);
        Assert.Equal(289_000, after.Cash.Refunds);
        Assert.Equal(2_050_000, after.Cash.Expected);
    }
}
