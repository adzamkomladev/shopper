using Shopper.Domain;
using Shopper.Domain.Customers;
using Shopper.Domain.Sales;
using Shopper.Tests.Support;

namespace Shopper.Tests.Tills;

/// <summary>Selling on account and with points from a native till, and taking money onto an account.</summary>
public sealed class TillAccountTests
{
    private const string Milo = "6034000120024";

    [Fact]
    public async Task Credit_and_cash_pay_one_sale_and_the_account_owes_the_credit()
    {
        await using var database = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        await using var till = await TestTill.EnrolAsync(box, database, shop);
        var efua = await till.ReadyAsync();
        var esi = Assert.Single(await till.Till.Customers.FindAsync(efua, "0244111222"));
        var basket = await till.Counter.ScanAsync(efua, Milo);
        Assert.Equal("CUSTOMER_UNKNOWN", await RefusedAsync(() => PayCreditAsync(basket, 400_000)));
        basket = await till.Counter.AttachAsync(efua, esi.Id);
        Assert.Equal(20_000_000, (await till.Counter.AccountAsync(efua, esi.Id)).Available);

        var part = await PayCreditAsync(basket, 400_000);
        Assert.Null(part.Receipt);
        Assert.Equal("held", await HoldAsync());
        // Taken off again, the money is free for the next till to spend.
        var without = await till.Counter.RemoveTenderAsync(efua, part.Basket.Tenders.Single().Id);
        Assert.Equal("released", await HoldAsync());
        Assert.Equal(20_000_000, (await till.Counter.AccountAsync(efua, esi.Id)).Available);

        part = await PayCreditAsync(without, 400_000);
        Assert.Equal("TENDER_ACTIVE", await RefusedAsync(() => till.Counter.AttachAsync(efua, null)));
        Assert.Equal("TENDER_ACTIVE", await RefusedAsync(() => till.Counter.HoldAsync(efua, null)));
        Assert.NotNull((await till.Counter.PayAsync(efua, part.Basket, TestTill.Cash(289_000))).Receipt);
        await till.Till.SyncOnceAsync();

        Assert.Equal("400000", await database.OneAsync($"SELECT sum(amount) FROM credit_entry WHERE customer_id = '{esi.Id}'"));
        Assert.Equal("0", await database.OneAsync("SELECT sum(amount) FROM journal_line"));
        Assert.Equal(0, till.Till.Status.Blocked);

        // They pay some of it back at the drawer.
        var slip = await till.Till.Accounts.TakeAsync(efua, esi.Id, TenderKinds.Cash, 150_000);
        Assert.Equal(("Auntie Esi Chop Bar", 150_000), (slip.Customer, slip.Amount));
        Assert.Equal(1, await WaitingAsync(till));
        await till.Till.SyncOnceAsync();
        Assert.Equal((0, 0), (till.Till.Status.Pending, till.Till.Status.Blocked));
        Assert.Equal("250000", await database.OneAsync($"SELECT sum(amount) FROM credit_entry WHERE customer_id = '{esi.Id}'"));

        Task<Desktop.Selling.PaymentTaken> PayCreditAsync(Desktop.Selling.BasketView on, long amount) =>
            till.Counter.PayOnAccountAsync(efua, on, TenderKinds.Credit, amount);
        Task<string> HoldAsync() => database.OneAsync("SELECT status FROM account_hold ORDER BY created_at DESC LIMIT 1");
    }

    [Fact]
    public async Task Points_pay_what_they_are_worth_and_no_more_than_there_are()
    {
        await using var database = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        await using var till = await TestTill.EnrolAsync(box, database, shop);
        var efua = await till.ReadyAsync();
        var kofi = Assert.Single(await till.Till.Customers.FindAsync(efua, "kofi"));
        await till.Counter.AttachAsync(efua, kofi.Id);
        var basket = await till.Counter.ScanAsync(efua, Milo);
        Assert.Equal("POINTS_SHORT", await RefusedAsync(() => PayPointsAsync(basket, 10)));
        basket = await till.Counter.SetQuantityAsync(efua, basket.Quote.Lines[0].Draft.Id, 20_000);
        await till.Counter.PayAsync(efua, basket, TestTill.Cash(14_000_000));
        await till.Till.SyncOnceAsync();
        var earned = (await till.Counter.AccountAsync(efua, kofi.Id)).Points;
        Assert.True(earned > 50, $"{earned} points");

        await till.Counter.AttachAsync(efua, kofi.Id);
        basket = await till.Counter.ScanAsync(efua, Milo);
        var part = await PayPointsAsync(basket, 50);
        Assert.Equal((5_000, 50L), (part.Basket.Tenders.Single().Amount, part.Basket.Tenders.Single().Points!.Value));
        Assert.NotNull((await till.Counter.PayAsync(efua, part.Basket, TestTill.Cash(684_000))).Receipt);
        await till.Till.SyncOnceAsync();
        Assert.Equal("-50", await database.OneAsync("SELECT sum(points) FROM loyalty_entry WHERE points < 0"));
        Assert.Equal("0", await database.OneAsync("SELECT sum(amount) FROM journal_line"));

        var report = await till.Till.Shifts.ReportAsync(await till.SignInAsync("Yaw Boateng", "1357"));
        Assert.Equal((50L, 5_000L), (report.Account.Points, report.Account.PointsValue));

        Task<Desktop.Selling.PaymentTaken> PayPointsAsync(Desktop.Selling.BasketView on, int points) =>
            till.Counter.PayOnAccountAsync(efua, on, TenderKinds.Loyalty, points: points);
    }

    [Fact]
    public async Task Without_the_server_an_account_cannot_be_spent_but_can_be_paid_onto()
    {
        await using var database = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        await using var till = await TestTill.EnrolAsync(box, database, shop);
        var efua = await till.ReadyAsync();
        await box.KillAsync();

        var ama = await till.Till.Customers.CreateAsync(
            efua,
            new("Ama Serwaa", "0551234567", CustomerKinds.Individual, null, null)
        );
        await till.Counter.AttachAsync(efua, ama.Id);
        var basket = await till.Counter.ScanAsync(efua, Milo);
        Assert.Equal(
            "OFFLINE",
            await RefusedAsync(() => till.Counter.PayOnAccountAsync(efua, basket, TenderKinds.Credit, 100_000))
        );
        await till.Till.Accounts.TakeAsync(efua, ama.Id, TenderKinds.Cash, 500_000);
        Assert.Equal(
            "OFFLINE",
            await RefusedAsync(() => till.Till.Accounts.TakeAsync(efua, ama.Id, TenderKinds.Momo, 500_000, "9988776655"))
        );
        await box.StartAsync();
        // The customer reaches the server before the money that is theirs.
        await till.Till.SyncOnceAsync();
        Assert.Equal("-500000", await database.OneAsync($"SELECT sum(amount) FROM credit_entry WHERE customer_id = '{ama.Id}'"));
        // A deposit can be spent like any credit.
        var done = await till.Counter.PayOnAccountAsync(efua, await till.Counter.ReadAsync(efua), TenderKinds.Credit, 500_000);
        Assert.Equal(189_000, done.Basket.Due(TenderKinds.Card).Balance);
    }

    [Fact]
    public async Task One_MoMo_transfer_is_paid_onto_an_account_once_whichever_till_types_it()
    {
        await using var database = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        await using var first = await TestTill.EnrolAsync(box, database, shop, "Till 2");
        await using var second = await TestTill.EnrolAsync(box, database, shop, "Till 3");
        var efua = await first.ReadyAsync();
        var yaw = await second.ReadyAsync("Yaw Boateng", "1357");
        var esi = Assert.Single(await first.Till.Customers.FindAsync(efua, "0244111222"));
        await first.Till.Accounts.TakeAsync(efua, esi.Id, TenderKinds.Momo, 500_000, "MP99.1a");
        Assert.Equal(
            "REFERENCE_USED",
            await RefusedAsync(() => first.Till.Accounts.TakeAsync(efua, esi.Id, TenderKinds.Momo, 500_000, "mp99.1A "))
        );
        var payments = new Shopper.Application.Customers.AccountPayments(shop.Commands);
        var office = new Shopper.Persistence.Commands.CommandContext(first.Till.Register.OrgId, "test") { ActorId = yaw.UserId };
        Assert.Equal(
            "PAYMENT_INVALID",
            await RefusedAsync(() => payments.RecordAsync(office, Guid.CreateVersion7(), esi.Id, "momo", 500_000, null, default))
        );
        Assert.Equal(
            "REFERENCE_USED",
            await RefusedAsync(() =>
                payments.RecordAsync(office, Guid.CreateVersion7(), esi.Id, "momo", 500_000, " mp99.1A ", default)
            )
        );
        // Refused before anyone gets a slip, and nothing is left behind.
        Assert.Equal(
            "REFERENCE_USED",
            await RefusedAsync(() => second.Till.Accounts.TakeAsync(yaw, esi.Id, TenderKinds.Momo, 500_000, "MP99.1a"))
        );
        await first.Till.SyncOnceAsync();
        await second.Till.SyncOnceAsync();
        Assert.Equal((0, 0), (first.Till.Status.Pending, first.Till.Status.Blocked));
        Assert.Equal((0, 0), (second.Till.Status.Pending, second.Till.Status.Blocked));
        Assert.Equal("-500000", await database.OneAsync($"SELECT sum(amount) FROM credit_entry WHERE customer_id = '{esi.Id}'"));
    }

    [Fact]
    public async Task An_unanswered_wallet_transfer_waits_for_sync_without_a_success_slip()
    {
        await using var database = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        await using var till = await TestTill.EnrolAsync(box, database, shop);
        var efua = await till.ReadyAsync();
        var esi = Assert.Single(await till.Till.Customers.FindAsync(efua, "0244111222"));
        await using (var slow = await database.Source.OpenConnectionAsync())
        {
            await using var command = slow.CreateCommand();
            command.CommandText = "SELECT pg_advisory_lock(hashtextextended((SELECT id::text FROM org), 0))";
            await command.ExecuteNonQueryAsync();
            Assert.Equal(
                "PAYMENT_UNCONFIRMED",
                await RefusedAsync(() => till.Till.Accounts.TakeAsync(efua, esi.Id, TenderKinds.Momo, 500_000, "MP99.1a"))
            );
            Assert.Equal(1, await WaitingAsync(till));
            command.CommandText = "SELECT pg_advisory_unlock_all()";
            await command.ExecuteNonQueryAsync();
        }
        await till.RestartAsync();
        await till.Till.SyncOnceAsync();
        Assert.Equal(0, await WaitingAsync(till));
        Assert.Equal("-500000", await database.OneAsync($"SELECT sum(amount) FROM credit_entry WHERE customer_id = '{esi.Id}'"));
    }

    private static async Task<int> WaitingAsync(TestTill till) =>
        int.Parse(await till.OneAsync("SELECT count(*) FROM account_payment WHERE accepted_at IS NULL"));

    private static async Task<string> RefusedAsync(Func<Task> attempt) => (await Assert.ThrowsAsync<RuleException>(attempt)).Code;
}
