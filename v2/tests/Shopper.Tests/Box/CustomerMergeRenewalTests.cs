using System.Text.Json;
using Shopper.Contracts;
using Shopper.Domain;
using Shopper.Domain.Sales;
using Shopper.Sync;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

public sealed class CustomerMergeRenewalTests
{
    [Fact]
    public async Task An_expired_hold_released_by_merge_cannot_finish_the_open_basket()
    {
        await using var db = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(db);
        await using var box = await Box.StartAsync(db);
        await using var till = await TestTill.EnrolAsync(box, db, shop);
        var cashier = await till.ReadyAsync();
        var customer = Assert.Single(await till.Till.Customers.FindAsync(cashier, "0244111222"));
        await till.Counter.AttachAsync(cashier, customer.Id);
        var basket = await till.Counter.ScanAsync(cashier, WebCounter.Milo);
        var partial = await till.Counter.PayOnAccountAsync(cashier, basket, TenderKinds.Credit, 400_000);
        await AgeAsync(db, till);
        using var client = new ShopClient(box.Address, new ServerTrust(null));
        var owner = await client.ManageAsync("ama@makola.test", "makola-owner", "");
        var row = Assert.Single((await client.DeskAsync("customers", "Esi Quaye", "", 0, owner.Token)).Rows, r =>
            r.Id == customer.Id.ToString()
        );
        await client.SubmitAsync(
            new DeskEdit(
                "customers",
                "merge",
                Guid.CreateVersion7(),
                row.Id,
                row.Version,
                new() { ["phone"] = "0205556677", ["name"] = "Kofi Asare" }
            ),
            owner.Token
        );
        var shown = await till.Counter.ReadAsync(cashier);
        await Assert.ThrowsAsync<RuleException>(() => till.Counter.PayAsync(cashier, shown, TestTill.Cash(289_000)));
        Assert.Equal("0", await till.OneAsync("SELECT count(*) FROM local_sale"));
        Assert.Equal("1", await till.OneAsync("SELECT count(*) FROM sale_draft WHERE status='open'"));
        Assert.Equal("1", await till.OneAsync("SELECT count(*) FROM sale_draft_line"));
        var corrected = await till.Counter.RemoveTenderAsync(cashier, partial.Basket.Tenders.Single().Id);
        Assert.Empty(corrected.Tenders);
        Assert.Single(corrected.Quote.Lines);
    }

    [Fact]
    public async Task A_sale_that_renews_a_hold_is_recorded_no_earlier_than_the_renewal()
    {
        await using var db = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(db);
        await using var box = await Box.StartAsync(db);
        await using var till = await TestTill.EnrolAsync(box, db, shop);
        var cashier = await till.ReadyAsync();
        var customer = Assert.Single(await till.Till.Customers.FindAsync(cashier, "0244111222"));
        await till.Counter.AttachAsync(cashier, customer.Id);
        var basket = await till.Counter.ScanAsync(cashier, WebCounter.Milo);
        await till.Counter.PayOnAccountAsync(cashier, basket, TenderKinds.Credit, 400_000);
        await AgeAsync(db, till);
        // A one-second clock correction makes the network ordering visible at millisecond precision.
        await till.Till.Store.WriteAsync(sqlite => TestTill.Rows(sqlite, "UPDATE till_state SET clock_offset_ms=1000"));
        await till.RestartAsync();
        Assert.NotNull(
            (await till.Counter.PayAsync(cashier, await till.Counter.ReadAsync(cashier), TestTill.Cash(289_000))).Receipt
        );
        using var json = JsonDocument.Parse(await till.OneAsync("SELECT event FROM outbox"));
        var sale = SaleEvents.Decode(json.RootElement).Sale;
        Assert.Equal(
            "1",
            await db.OneAsync(
                $"SELECT count(*) FROM account_hold WHERE customer_id='{customer.Id}' AND status='held' AND created_at > now()-interval '1 minute'"
            )
        );
        Assert.Equal(
            "1",
            await db.OneAsync(
                $"SELECT count(*) FROM account_hold WHERE customer_id='{customer.Id}' AND created_at <= '{sale.At:O}'::timestamptz"
            )
        );
    }

    private static async Task AgeAsync(Database db, TestTill till)
    {
        await db.RunAsync("UPDATE account_hold SET created_at=now()-interval '61 minutes' WHERE status='held'");
        await till.Till.Store.WriteAsync(sqlite =>
            TestTill.Rows(sqlite, "UPDATE sale_draft_tender SET created_at = '2020-01-01T00:00:00Z'")
        );
    }
}
