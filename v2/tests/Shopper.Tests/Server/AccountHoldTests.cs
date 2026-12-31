using Shopper.Application.Customers;
using Shopper.Contracts;
using Shopper.Domain;
using Shopper.Persistence;
using Shopper.Tests.Support;

namespace Shopper.Tests.Server;

/// <summary>Credit and points set aside for one payment, so two registers never spend the same cedi.</summary>
public sealed class AccountHoldTests
{
    private const long Limit = 2_000_000;

    private sealed record Counter(Database Database, AccountHolds Holds, Guid SessionId, string Proof) : IAsyncDisposable
    {
        public static async Task<Counter> OpenAsync()
        {
            var database = await Database.CreateAsync(Accounts.Dump);
            // The recorded session belongs to the recorded day; a hold is judged now. The recording's own holds are released.
            await database.RunAsync(
                "UPDATE cashier_session SET issued_at = now() - interval '1 hour', expires_at = now() + interval '1 hour';"
                    + "UPDATE account_hold SET status = 'released'"
            );
            return new Counter(database, new AccountHolds(new Shop(database).Commands), Accounts.SessionId, Accounts.Proof);
        }

        public Task<HoldReply> TakeAsync(string kind, long size, Guid? id = null, Guid? customer = null) =>
            Holds.CreateAsync(
                Accounts.Register,
                new HoldRequest(
                    Guid.CreateVersion7(),
                    Proof,
                    new HoldBody(
                        id ?? Guid.CreateVersion7(),
                        Accounts.Register.OrgId,
                        SessionId,
                        customer ?? Accounts.Business,
                        kind,
                        kind == "credit" ? size : null,
                        kind == "loyalty" ? (int)size : null
                    )
                ),
                "test",
                CancellationToken.None
            );

        public Task<HoldReply> ReleaseAsync(Guid id) =>
            Holds.ReleaseAsync(
                Accounts.Register,
                id,
                new ReleaseRequest(Guid.CreateVersion7(), Proof, new AccountSession(Accounts.Register.OrgId, SessionId)),
                "test",
                CancellationToken.None
            );

        public async Task<long> AvailableAsync()
        {
            await using var db = await Database.Source.OpenConnectionAsync();
            return (await CustomerReader.AccountAsync(db, Accounts.Register.OrgId, Accounts.Business, CancellationToken.None))
                .Account
                .Available;
        }

        public ValueTask DisposeAsync() => Database.DisposeAsync();
    }

    [Fact]
    public async Task Registers_racing_for_the_last_of_a_limit_never_pass_it()
    {
        await using var counter = await Counter.OpenAsync();
        var tries = await Task.WhenAll(
            Enumerable
                .Range(0, 10)
                .Select(async _ =>
                {
                    try
                    {
                        await counter.TakeAsync("credit", 500_000);
                        return "held";
                    }
                    catch (RuleException refused)
                    {
                        return refused.Code;
                    }
                })
        );
        Assert.Equal(4, tries.Count(t => t == "held"));
        Assert.Equal(6, tries.Count(t => t == "CREDIT_LIMIT"));
        Assert.Equal(0, await counter.AvailableAsync());
    }

    [Fact]
    public async Task A_hold_asked_for_twice_is_one_hold_and_a_released_one_gives_the_credit_back()
    {
        await using var counter = await Counter.OpenAsync();
        var id = Guid.CreateVersion7();
        Assert.False((await counter.TakeAsync("credit", 300_000, id)).Replayed);
        Assert.True((await counter.TakeAsync("credit", 300_000, id)).Replayed);
        var other = await Assert.ThrowsAsync<RuleException>(() => counter.TakeAsync("credit", 400_000, id));
        Assert.Equal("CONFLICT", other.Code);
        Assert.Equal(Limit - 300_000, await counter.AvailableAsync());

        Assert.Equal("released", (await counter.ReleaseAsync(id)).Hold.Status);
        Assert.Equal("released", (await counter.ReleaseAsync(id)).Hold.Status);
        Assert.Equal(Limit, await counter.AvailableAsync());
    }

    [Fact]
    public async Task A_forgotten_hold_stops_counting_after_an_hour()
    {
        await using var counter = await Counter.OpenAsync();
        await counter.TakeAsync("credit", Limit);
        Assert.Equal(0, await counter.AvailableAsync());
        await counter.Database.RunAsync("UPDATE account_hold SET created_at = now() - interval '61 minutes'");
        Assert.Equal(Limit, await counter.AvailableAsync());
    }

    /// <summary>The till asks again for the hold it already has before it takes the money.</summary>
    [Fact]
    public async Task A_lapsed_hold_is_renewed_only_while_there_is_still_credit_for_it()
    {
        await using var counter = await Counter.OpenAsync();
        var id = Guid.CreateVersion7();
        await counter.TakeAsync("credit", Limit, id);
        await LapseAsync();
        await counter.TakeAsync("credit", Limit, id);
        Assert.Equal(0, await counter.AvailableAsync());
        // Asked for twice, set aside twice: both are in the log. Asking while it still counts changes nothing.
        await counter.TakeAsync("credit", Limit, id);
        Assert.Equal(
            "2",
            await counter.Database.OneAsync("SELECT count(*) FROM audit_log WHERE command = 'customer.hold.create'")
        );

        await LapseAsync();
        await counter.TakeAsync("credit", 100_000);
        var refused = await Assert.ThrowsAsync<RuleException>(() => counter.TakeAsync("credit", Limit, id));
        Assert.Equal("CREDIT_LIMIT", refused.Code);

        Task LapseAsync() => counter.Database.RunAsync("UPDATE account_hold SET created_at = now() - interval '61 minutes'");
    }

    [Theory]
    [InlineData("over the limit", "CREDIT_LIMIT")]
    [InlineData("not verified", "NOT_ELIGIBLE")]
    [InlineData("archived", "NOT_ELIGIBLE")]
    [InlineData("more points than they have", "POINTS_SHORT")]
    [InlineData("points switched off", "LOYALTY_OFF")]
    [InlineData("nobody", "NOT_FOUND")]
    [InlineData("a session that ended", "INVALID_SESSION")]
    [InlineData("a cashier who may not sell", "PERMISSION_DENIED")]
    public async Task Nothing_is_set_aside_that_the_customer_cannot_spend(string why, string code)
    {
        await using var counter = await Counter.OpenAsync();
        var change = why switch
        {
            "not verified" => "UPDATE customer SET credit_limit = 0, kyc_verified_at = NULL",
            "archived" => "UPDATE customer SET archived_at = now()",
            "points switched off" => "UPDATE org SET loyalty_enabled = false",
            "a session that ended" => "UPDATE cashier_session SET expires_at = now() - interval '1 minute'",
            "a cashier who may not sell" => "UPDATE cashier_session SET permissions = '[]'",
            _ => "SELECT 1",
        };
        await counter.Database.RunAsync(change);
        var refused = await Assert.ThrowsAsync<RuleException>(() =>
            why switch
            {
                "over the limit" => counter.TakeAsync("credit", Limit + 100),
                "more points than they have" => counter.TakeAsync("loyalty", 151),
                "points switched off" => counter.TakeAsync("loyalty", 10),
                "nobody" => counter.TakeAsync("credit", 100, customer: Guid.CreateVersion7()),
                _ => counter.TakeAsync("credit", 100),
            }
        );
        Assert.Equal(code, refused.Code);
        Assert.Equal(["0"], await counter.Database.RowsAsync("SELECT count(*) FROM account_hold WHERE status = 'held'"));
        if (code is "CREDIT_LIMIT" or "POINTS_SHORT")
            Assert.Equal(code == "CREDIT_LIMIT" ? Limit : 150, refused.Available);
    }
}
