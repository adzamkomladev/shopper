using Shopper.Contracts;
using Shopper.Domain.Sales;
using Shopper.Sync;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

public sealed class CustomerMergeRecoveryTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Completed_account_sale_uploads_after_expired_hold_and_customer_merge(bool explicitlyReleased)
    {
        await using var database = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(database);
        await database.RunAsync(
            "SET session_replication_role = replica; UPDATE price SET valid_from=now()-interval '2 hours'; RESET session_replication_role"
        );
        await using var box = await Box.StartAsync(database);
        using var legacy = new LegacyHoldProxy(box.Address);
        await using var till = await TestTill.EnrolAsync(box, database, shop, address: legacy.Address);
        var signedIn = await till.ReadyAsync();
        // Simulate a sale made within the hold's hour, then a later server-side merge.
        var soldAt = DateTimeOffset.UtcNow.AddMinutes(-30);
        await database.RunAsync(
            $"UPDATE cashier_session SET issued_at=now()-interval '2 hours' WHERE id='{signedIn.Session.Id}'"
        );
        var cashier = signedIn with { Session = signedIn.Session with { IssuedAt = soldAt.AddMinutes(-30) } };
        await till.RestartAsync(() => soldAt);
        var duplicate = Assert.Single(await till.Till.Customers.FindAsync(cashier, "0244111222"));
        var winner = Guid.Parse(await database.OneAsync("SELECT id FROM customer WHERE name='Kofi Asare'"));
        await till.Counter.AttachAsync(cashier, duplicate.Id);
        var basket = await till.Counter.ScanAsync(cashier, WebCounter.Milo);
        var part = await till.Counter.PayOnAccountAsync(cashier, basket, TenderKinds.Credit, 400_000);
        Assert.Equal(1, legacy.Holds);
        var sale = await till.Counter.PayAsync(cashier, part.Basket, TestTill.Cash(289_000));
        Assert.NotNull(sale.Receipt);
        Assert.Equal("0", await database.OneAsync("SELECT count(*) FROM sale"));
        using var eventJson = System.Text.Json.JsonDocument.Parse(await till.OneAsync("SELECT event FROM outbox"));
        var recorded = SaleEvents.Decode(eventJson.RootElement).Sale;
        await database.RunAsync(
            $"UPDATE account_hold SET created_at=now()-interval '61 minutes' WHERE customer_id='{duplicate.Id}' AND status='held'"
        );
        Assert.Equal(
            "1",
            await database.OneAsync(
                $"SELECT count(*) FROM account_hold WHERE customer_id='{duplicate.Id}' AND created_at <= '{recorded.At:O}'::timestamptz AND created_at + interval '1 hour' > '{recorded.At:O}'::timestamptz"
            )
        );

        if (explicitlyReleased)
            await database.RunAsync(
                $"UPDATE account_hold SET status='released' WHERE customer_id='{duplicate.Id}' AND status='held'"
            );

        using var client = new ShopClient(box.Address, new ServerTrust(null));
        var owner = await client.ManageAsync("ama@makola.test", "makola-owner", "");
        var row = Assert.Single((await client.DeskAsync("customers", "Esi Quaye", "", 0, owner.Token)).Rows, r =>
            r.Id == duplicate.Id.ToString()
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
        await till.Till.SyncOnceAsync();
        if (explicitlyReleased)
        {
            Assert.Equal((0, 1), (till.Till.Status.Pending, till.Till.Status.Blocked));
            Assert.StartsWith("INVALID_PAYMENT", await till.OneAsync("SELECT blocked_reason FROM outbox"));
            Assert.Equal("0", await database.OneAsync("SELECT count(*) FROM sale"));
            return;
        }
        Assert.True(
            till.Till.Status.Blocked == 0,
            till.Till.Status.Blocked == 0
                ? ""
                : await till.OneAsync("SELECT blocked_reason FROM outbox WHERE blocked_reason IS NOT NULL")
        );
        Assert.Equal((0, 0), (till.Till.Status.Pending, till.Till.Status.Blocked));
        Assert.Equal("1", await database.OneAsync("SELECT count(*) FROM sale"));
        Assert.Equal(
            "400000",
            await database.OneAsync($"SELECT coalesce(sum(amount),0) FROM credit_entry WHERE customer_id='{winner}'")
        );
        Assert.Equal("0", await database.OneAsync("SELECT sum(amount) FROM journal_line"));
    }
}
