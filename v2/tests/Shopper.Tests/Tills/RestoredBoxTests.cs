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
}
