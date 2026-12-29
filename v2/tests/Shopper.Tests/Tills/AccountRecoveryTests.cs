using Shopper.Domain.Customers;
using Shopper.Domain.Sales;
using Shopper.Tests.Support;

namespace Shopper.Tests.Tills;

/// <summary>A backup may contain every sale and still have lost a customer's deposit or edit.</summary>
public sealed class AccountRecoveryTests
{
    [Theory]
    [InlineData("customer")]
    [InlineData("deposit")]
    [InlineData("correction")]
    public async Task Reconnect_restores_the_missing_change_when_sales_and_stock_agree(string missing)
    {
        await using var database = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        await using var till = await TestTill.EnrolAsync(box, database, shop);
        var efua = await till.ReadyAsync();
        var esi = Assert.Single(await till.Till.Customers.FindAsync(efua, "0244111222"));
        await box.KillAsync();
        await database.BackUpAsync();
        await box.StartAsync();
        if (missing == "deposit")
            await till.Till.Accounts.TakeAsync(efua, esi.Id, TenderKinds.Cash, 150_000);
        if (missing == "customer")
            await till.Till.Customers.CreateAsync(efua, new("Abena", "0551234567", CustomerKinds.Individual, null, null));
        if (missing == "correction")
            await till.Till.Customers.EditAsync(efua, esi, esi.Fields with { Name = "Auntie Esi" });
        await till.Till.SyncOnceAsync();
        var query = missing switch
        {
            "deposit" => "SELECT count(*) FROM credit_entry WHERE amount = -150000 AND kind = 'payment'",
            "customer" => "SELECT count(*) FROM customer WHERE name = 'Abena'",
            _ => $"SELECT count(*) FROM customer WHERE id = '{esi.Id}' AND name = 'Auntie Esi'",
        };
        Assert.Equal("1", await database.OneAsync(query));
        await box.KillAsync();
        await database.RestoreAsync();
        Assert.Equal("0", await database.OneAsync(query));
        await box.StartAsync();
        await till.RestartAsync();
        await till.Till.SyncOnceAsync();
        await till.RestartAsync();
        await till.Till.SyncOnceAsync();
        Assert.Equal("1", await database.OneAsync(query));
        Assert.Equal("1", await till.OneAsync("SELECT count(*) FROM till_audit WHERE command='till.sync.replay'"));
        Assert.Equal((0, 0), (till.Till.Status.Pending, till.Till.Status.Blocked));
    }

    /// <summary>Another till's sale brings the customer back first. The box must still count them for the till that added them.</summary>
    [Fact]
    public async Task A_customer_another_till_brought_back_is_replayed_once()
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
        await first.Till.Customers.CreateAsync(efua, new("Abena", "0551234567", CustomerKinds.Individual, null, null));
        await first.Till.SyncOnceAsync();
        await second.Till.SyncOnceAsync();
        var abena = Assert.Single(await second.Till.Customers.FindAsync(yaw, "0551234567"));
        await second.Counter.ScanAsync(yaw, WebCounter.Milo);
        var basket = await second.Counter.AttachAsync(yaw, abena.Id);
        await second.Counter.PayAsync(yaw, basket, TestTill.Cash(700_000));
        await second.Till.SyncOnceAsync();

        await box.KillAsync();
        await database.RestoreAsync();
        await box.StartAsync();
        await second.RestartAsync();
        await second.Till.SyncOnceAsync();
        Assert.Equal("1", await database.OneAsync("SELECT count(*) FROM audit_log WHERE command = 'customer.sale.create'"));
        for (var i = 0; i < 3; i++)
        {
            await first.RestartAsync();
            await first.Till.SyncOnceAsync();
        }
        Assert.Equal("1", await first.OneAsync("SELECT count(*) FROM till_audit WHERE command='till.sync.replay'"));
        Assert.Equal((0, 0), (first.Till.Status.Pending, first.Till.Status.Blocked));
        Assert.Equal("1", await database.OneAsync("SELECT count(*) FROM customer WHERE name = 'Abena'"));
    }
}
