using Shopper.Application.Customers;
using Shopper.Domain;
using Shopper.Domain.Customers;
using Shopper.Persistence.Commands;
using Shopper.Tests.Support;

namespace Shopper.Tests.Server;

/// <summary>What the back office does to an account, and what time does to it.</summary>
public sealed class CustomerAccountTests : IAsyncLifetime
{
    private static readonly CancellationToken Ct = CancellationToken.None;
    private static readonly CommandContext Office = new(Accounts.Register.OrgId, "test") { ActorId = Accounts.CashierId };
    private Shop _shop = null!;

    public async ValueTask InitializeAsync()
    {
        _shop = new Shop(await Database.CreateAsync(Accounts.Dump));
        await _shop.Database.RunAsync("UPDATE account_hold SET status = 'released'");
    }

    public ValueTask DisposeAsync() => _shop.Database.DisposeAsync();

    private async Task<AccountView> AccountAsync(Guid id)
    {
        await using var db = await _shop.Database.Source.OpenConnectionAsync(Ct);
        return (await CustomerReader.AccountAsync(db, Accounts.Register.OrgId, id, Ct)).Account;
    }

    [Fact]
    public async Task A_wallet_payment_id_cannot_be_reused_for_another_transfer()
    {
        var payments = new AccountPayments(_shop.Commands);
        var id = Guid.CreateVersion7();
        await payments.RecordAsync(Office, id, Accounts.Business, "momo", 500_000, "AB123", Ct);
        Assert.True((await payments.RecordAsync(Office, id, Accounts.Business, "momo", 500_000, " ab123 ", Ct)).Replayed);
        await Refused("CONFLICT", () => payments.RecordAsync(Office, id, Accounts.Business, "momo", 500_000, "OTHER", Ct));
        await Refused("CONFLICT", () => payments.RecordAsync(Office, id, Accounts.Business, "momo", 500_001, "AB123", Ct));
    }

    private Task<Guid> AddAsync() =>
        new CustomerCommands(_shop.Commands).CreateAsync(
            Office,
            Guid.CreateVersion7(),
            new CustomerFields("Kojo", "0241112223", CustomerKinds.Individual, null, null),
            Ct
        );

    private Task OwesAsync(long amount, string since) =>
        _shop.Database.RunAsync(
            $"""
            INSERT INTO credit_entry (id, org_id, customer_id, kind, amount, reason, occurred_at)
            VALUES ('{Guid.CreateVersion7()}', '{Accounts.Register.OrgId}', '{Accounts.Business}', 'transfer', {amount}, 'opening', '{since}')
            """
        );

    [Fact]
    public async Task Credit_needs_an_identity_seen_by_someone_who_may_approve_it()
    {
        var limits = new CreditLimits(_shop.Commands);
        var id = await AddAsync();
        await _shop.Database.RevokeAsync("kyc.approve");
        await Refused("NOT_VERIFIED", () => limits.SetAsync(Office, id, 500_000, false, Ct));
        await Refused("FORBIDDEN", () => limits.SetAsync(Office, id, 500_000, true, Ct));
        await _shop.Database.GrantAsync("kyc.approve");
        await limits.SetAsync(Office, id, 500_000, true, Ct);
        Assert.Equal((500_000, 500_000), ((await AccountAsync(id)).Limit, (await AccountAsync(id)).Available));
        // Once seen, the card is not asked for again.
        await limits.SetAsync(Office, id, 700_000, false, Ct);
        Assert.Equal(700_000, (await AccountAsync(id)).Limit);
    }

    [Fact]
    public async Task A_payment_in_the_office_lowers_what_is_owed_once()
    {
        var payments = new AccountPayments(_shop.Commands);
        await OwesAsync(300_000, "2026-01-10");
        var id = Guid.CreateVersion7();
        await payments.RecordAsync(Office, id, Accounts.Business, "card", 100_000, null, Ct);
        Assert.True((await payments.RecordAsync(Office, id, Accounts.Business, "card", 100_000, null, Ct)).Replayed);
        await Refused("CONFLICT", () => payments.RecordAsync(Office, id, Accounts.Business, "card", 200_000, null, Ct));
        await Refused("PAYMENT_INVALID", () =>
            payments.RecordAsync(Office, Guid.CreateVersion7(), Accounts.Business, "card", 0, null, Ct)
        );
        // Weighed goods can leave a debt finer than a pesewa. It can be paid to the last of it.
        await payments.RecordAsync(Office, Guid.CreateVersion7(), Accounts.Business, "cash", 199_992, null, Ct);
        Assert.Equal(8, (await AccountAsync(Accounts.Business)).Balance);
        // 34.608 is shown as 34.61, and paying what is shown leaves nothing behind. Sent twice, it is still one payment.
        await OwesAsync(346_072, "2026-01-11");
        id = Guid.CreateVersion7();
        await payments.RecordAsync(Office, id, Accounts.Business, "cash", 346_100, null, Ct);
        Assert.Equal(0, (await AccountAsync(Accounts.Business)).Balance);
        Assert.True((await payments.RecordAsync(Office, id, Accounts.Business, "cash", 346_100, null, Ct)).Replayed);
    }

    [Fact]
    public async Task A_customer_who_owes_or_holds_points_cannot_be_archived()
    {
        var customers = new CustomerCommands(_shop.Commands);
        await Refused("POINTS_NOT_ZERO", () => customers.ArchiveAsync(Office, Accounts.Business, Ct));
        await OwesAsync(300_000, "2026-01-10");
        await Refused("BALANCE_NOT_ZERO", () => customers.ArchiveAsync(Office, Accounts.Business, Ct));
    }

    [Fact]
    public async Task Interest_is_charged_for_each_month_once_and_keeps_the_books_balanced()
    {
        await _shop.Database.RunAsync(
            "UPDATE org SET credit_interest_bps = 300, credit_terms_days = 30, loyalty_enabled = false"
        );
        await OwesAsync(1_000_000, "2026-01-10T09:00:00Z");
        var upkeep = new AccountUpkeep(_shop.Commands, _shop.Database.Source);
        var april = new DateTimeOffset(2026, 4, 15, 0, 0, 0, TimeSpan.Zero);
        // Due 9 February, so the first interest is 1 March and the second 1 April. Interest earns no interest.
        Assert.Equal(
            new DateTimeOffset(2026, 3, 1, 0, 0, 0, TimeSpan.Zero),
            await upkeep.NextDueAsync(Office.OrgId, Accounts.Business, Ct)
        );
        Assert.Equal(2, await upkeep.PostDueAsync(Office, Accounts.Business, april, Ct));
        Assert.Equal(0, await upkeep.PostDueAsync(Office, Accounts.Business, april, Ct));
        Assert.Equal(1_060_000, (await AccountAsync(Accounts.Business)).Balance);
        Assert.Equal(
            ["2026-03 30000", "2026-04 30000"],
            await _shop.Database.RowsAsync(
                "SELECT period || ' ' || amount FROM credit_entry WHERE kind = 'interest' ORDER BY period"
            )
        );
    }

    [Fact]
    public async Task Points_lapse_oldest_first_and_only_what_is_left_of_them()
    {
        var customer = await AddAsync();
        await _shop.Database.RunAsync(
            $"""
            UPDATE org SET loyalty_expiry_days = 365, credit_interest_bps = 0;
            INSERT INTO loyalty_entry (id, org_id, customer_id, reason, points, rate_bps, point_value, occurred_at) VALUES
              ('{Guid.CreateVersion7()}', '{Office.OrgId}', '{customer}', 'earn', 100, 100, 100, '2025-01-01T00:00:00Z'),
              ('{Guid.CreateVersion7()}', '{Office.OrgId}', '{customer}', 'earn', 50, 100, 100, '2025-06-01T00:00:00Z');
            INSERT INTO loyalty_entry (id, org_id, customer_id, reason, points, occurred_at) VALUES
              ('{Guid.CreateVersion7()}', '{Office.OrgId}', '{customer}', 'reverse', -30, '2025-07-01T00:00:00Z');
            """
        );
        var upkeep = new AccountUpkeep(_shop.Commands, _shop.Database.Source);
        var march = new DateTimeOffset(2026, 3, 1, 0, 0, 0, TimeSpan.Zero);
        Assert.Equal(1, await upkeep.PostDueAsync(Office, customer, march, Ct));
        Assert.Equal(0, await upkeep.PostDueAsync(Office, customer, march, Ct));
        Assert.Equal(50, (await AccountAsync(customer)).Points);
        Assert.Equal(
            new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.Zero),
            await upkeep.NextDueAsync(Office.OrgId, customer, Ct)
        );
    }

    /// <summary>100 earned, 40 spent, the other 60 lapsed. Then a refund gives the 40 back, and they are not lapsed again.</summary>
    [Fact]
    public async Task Points_given_back_after_their_lot_lapsed_stay_with_the_customer()
    {
        var customer = await AddAsync();
        await _shop.Database.RunAsync(
            $"""
            UPDATE org SET loyalty_expiry_days = 365, credit_interest_bps = 0;
            INSERT INTO loyalty_entry (id, org_id, customer_id, reason, points, rate_bps, point_value, occurred_at) VALUES
              ('{Guid.CreateVersion7()}', '{Office.OrgId}', '{customer}', 'earn', 100, 100, 100, '2025-01-01T00:00:00Z');
            INSERT INTO loyalty_entry (id, org_id, customer_id, reason, points, occurred_at) VALUES
              ('{Guid.CreateVersion7()}', '{Office.OrgId}', '{customer}', 'reverse', -40, '2025-07-01T00:00:00Z');
            """
        );
        var upkeep = new AccountUpkeep(_shop.Commands, _shop.Database.Source);
        var march = new DateTimeOffset(2026, 3, 1, 0, 0, 0, TimeSpan.Zero);
        Assert.Equal(1, await upkeep.PostDueAsync(Office, customer, march, Ct));
        await _shop.Database.RunAsync(
            $"""
            INSERT INTO loyalty_entry (id, org_id, customer_id, reason, points, occurred_at) VALUES
              ('{Guid.CreateVersion7()}', '{Office.OrgId}', '{customer}', 'reverse', 40, '2026-03-02T00:00:00Z');
            """
        );
        Assert.Null(await upkeep.NextDueAsync(Office.OrgId, customer, Ct));
        Assert.Equal(0, await upkeep.PostDueAsync(Office, customer, march.AddDays(5), Ct));
        Assert.Equal(40, (await AccountAsync(customer)).Points);
    }

    private static async Task Refused(string code, Func<Task> act) =>
        Assert.Equal(code, (await Assert.ThrowsAsync<RuleException>(act)).Code);
}
