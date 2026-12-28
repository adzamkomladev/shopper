using System.Net;
using Shopper.Domain;
using Shopper.Domain.Sales;
using Shopper.Sync;
using Shopper.Tests.Support;

namespace Shopper.Tests.Tills;

public sealed class AccountRecoveryTests
{
    [Theory]
    [InlineData(502)]
    [InlineData(503)]
    public async Task A_gateway_error_is_not_proof_that_the_request_never_left(int status)
    {
        var address = new Uri($"http://127.0.0.1:{Box.FreePort()}/");
        using var gateway = new HttpListener();
        gateway.Prefixes.Add(address.ToString());
        gateway.Start();
        using var client = new ShopClient(address, new ServerTrust(null), new DeviceCredential(Guid.CreateVersion7(), "test"));
        var request = client.SignInAsync(Guid.CreateVersion7(), "1234");
        var received = await gateway.GetContextAsync();
        received.Response.StatusCode = status;
        received.Response.Close();
        Assert.True((await Assert.ThrowsAsync<ServerUnreachable>(() => request)).Sent);
    }

    [Fact]
    public async Task The_till_has_the_transfer_on_disk_before_the_box_can_accept_it()
    {
        await using var database = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        await using var till = await TestTill.EnrolAsync(box, database, shop);
        var efua = await till.ReadyAsync();
        var esi = Assert.Single(await till.Till.Customers.FindAsync(efua, "0244111222"));
        await using var blocker = await database.Source.OpenConnectionAsync();
        await using var command = blocker.CreateCommand();
        command.CommandText = "SELECT pg_advisory_lock(hashtextextended((SELECT id::text FROM org), 0))";
        await command.ExecuteNonQueryAsync();
        var sending = till.Till.Accounts.TakeAsync(efua, esi.Id, TenderKinds.Momo, 500_000, "MP99.1a");
        await Until.TrueAsync(async () =>
            await database.OneAsync(
                """
                SELECT count(*) FROM pg_locks WHERE locktype = 'advisory' AND NOT granted
                  AND database = (SELECT oid FROM pg_database WHERE datname = current_database())
                """
            ) == "1"
        );
        var waiting = await till.RowsAsync("SELECT id FROM account_payment WHERE accepted_at IS NULL");
        command.CommandText = "SELECT pg_advisory_unlock_all()";
        await command.ExecuteNonQueryAsync();
        var slip = await sending;
        Assert.Equal(slip.Id.ToString(), Assert.Single(waiting));
        Assert.Equal(slip.Id.ToString(), await database.OneAsync("SELECT id FROM credit_entry WHERE kind = 'payment'"));
    }

    [Fact]
    public async Task A_missing_local_customer_stops_the_payment_before_the_box_credits_it()
    {
        await using var database = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        await using var till = await TestTill.EnrolAsync(box, database, shop);
        var efua = await till.ReadyAsync();
        var esi = Assert.Single(await till.Till.Customers.FindAsync(efua, "0244111222"));
        await till.Till.Store.WriteAsync(db => TestTill.Rows(db, "DELETE FROM customer_lookup"));
        var refused = await Assert.ThrowsAsync<RuleException>(() =>
            till.Till.Accounts.TakeAsync(efua, esi.Id, TenderKinds.Momo, 500_000, "MP99.1a")
        );
        Assert.Equal("CUSTOMER_UNKNOWN", refused.Code);
        Assert.Equal("0", await database.OneAsync($"SELECT count(*) FROM credit_entry WHERE customer_id = '{esi.Id}'"));
    }
}
