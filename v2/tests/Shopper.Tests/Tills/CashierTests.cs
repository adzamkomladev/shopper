using Shopper.Desktop.Registers;
using Shopper.Domain;
using Shopper.Domain.Sales;
using Shopper.Tests.Support;

namespace Shopper.Tests.Tills;

/// <summary>What a cashier can and cannot do on a native till, with and without its server.</summary>
public sealed class CashierTests
{
    private const string Milo = "6034000120024";

    [Fact]
    public async Task Without_the_server_a_known_cashier_continues_and_a_wrong_pin_locks()
    {
        await using var database = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        await using var till = await TestTill.EnrolAsync(box, database, shop);
        var online = await till.ReadyAsync();
        var everyone = await till.Till.SignIn.StaffAsync();
        await box.KillAsync();

        var offline = await till.SignInAsync("Efua Mensah", "1234");
        Assert.Equal(online.Session.Id, offline.Session.Id);
        Assert.NotNull((await till.SellAsync(offline, Milo, 1_000_000)).Receipt);
        // Someone who never signed in here has nothing to continue, whatever they type.
        var ama = everyone.Single(s => s.Name == "Ama Owusu");
        Assert.Equal("OFFLINE", await RefusedAsync(() => till.Till.SignIn.SignInAsync(ama, "2468")));

        var efua = everyone.Single(s => s.Name == "Efua Mensah");
        for (var attempt = 0; attempt < 5; attempt++)
            Assert.Equal("SIGN_IN", await RefusedAsync(() => till.Till.SignIn.SignInAsync(efua, "9999")));
        Assert.Equal("SIGN_IN_LOCKED", await RefusedAsync(() => till.Till.SignIn.SignInAsync(efua, "1234")));
        // Restarting is not a way round the lock.
        await till.RestartAsync();
        Assert.Equal("SIGN_IN_LOCKED", await RefusedAsync(() => till.Till.SignIn.SignInAsync(efua, "1234")));
        Assert.NotEqual(0, (await till.Till.Store.ReadAsync(OlderTillTests.Verify)).Count);
    }

    [Fact]
    public async Task Money_is_only_taken_in_an_open_shift_and_two_payments_can_cover_one_sale()
    {
        await using var database = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        await using var till = await TestTill.EnrolAsync(box, database, shop);
        await till.Till.SyncOnceAsync();
        var efua = await till.SignInAsync("Efua Mensah", "1234");
        var basket = await till.Counter.ScanAsync(efua, Milo);
        Assert.Equal(
            "SHIFT_REQUIRED",
            await RefusedAsync(() => till.Counter.PayAsync(efua, basket.Revision, TestTill.Cash(1_000_000)))
        );
        await till.Till.Shifts.OpenAsync(efua, 0);
        Assert.Equal("SHIFT_OPEN", await RefusedAsync(() => till.Till.Shifts.OpenAsync(efua, 0)));

        var card = new SaleTender(Guid.CreateVersion7(), TenderKinds.Card, 300_000) { ApprovalCode = "004512" };
        var part = await till.Counter.PayAsync(efua, basket.Revision, card);
        Assert.Null(part.Receipt);
        Assert.Equal(389_000, part.Basket.Due(TenderKinds.Cash).Balance);
        // The half-paid basket is still there after a restart.
        await till.RestartAsync();
        var kept = await till.Counter.ReadAsync(efua);
        Assert.Equal(300_000, kept.Tenders.Sum(t => t.Amount));

        var done = await till.Counter.PayAsync(efua, kept.Revision, TestTill.Cash(400_000));
        Assert.Equal((689_000, 700_000, 11_000), (done.Receipt!.Total, done.Receipt.Paid, done.Receipt.Change));
        await till.Till.SyncOnceAsync();
        Assert.Equal("0", await database.OneAsync("SELECT sum(amount) FROM journal_line"));
        Assert.Equal("2", await database.OneAsync("SELECT count(*) FROM sale_tender"));
    }

    [Fact]
    public async Task An_upgraded_till_sends_the_sale_v1_left_waiting()
    {
        await using var database = await Database.CreateAsync();
        await using var box = await Box.StartAsync(database);
        using var older = new OlderProfile(box.Address);
        var folder = TestTill.NewFolder();
        using (var home = RegisterHome.Take(folder)!)
            Assert.True(OlderTill.MoveIn(home, older.Folder));
        var before = int.Parse(await database.OneAsync("SELECT count(*) FROM sale"));

        await using var till = await TestTill.OpenAsync(folder);
        await till.Till.SyncOnceAsync();

        Assert.Equal("0", await till.OneAsync("SELECT count(*) FROM outbox"));
        Assert.Equal(before + 1, int.Parse(await database.OneAsync("SELECT count(*) FROM sale")));
        Assert.Equal("0", await database.OneAsync("SELECT sum(amount) FROM journal_line"));
    }

    private static async Task<string> RefusedAsync(Func<Task> attempt) => (await Assert.ThrowsAsync<RuleException>(attempt)).Code;
}
