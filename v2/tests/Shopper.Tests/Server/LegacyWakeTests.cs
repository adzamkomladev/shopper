using Shopper.Application.Payments;
using Shopper.Domain;
using Shopper.Domain.Refunds;
using Shopper.Persistence.Commands;
using Shopper.Tests.Support;

namespace Shopper.Tests.Server;

/// <summary>Money moves on a shop upgraded from v1, whose engine left its own runs behind: the money is always kept.</summary>
public sealed class LegacyWakeTests : IAsyncLifetime
{
    private static readonly Guid Org = Accounts.Register.OrgId;
    private Database _database = null!;
    private Shop _shop = null!;

    public async ValueTask InitializeAsync()
    {
        _database = await Database.CreateAsync(Accounts.Dump);
        _shop = new Shop(_database);
        await _database.RunAsync("UPDATE org SET credit_interest_bps = 300");
    }

    public ValueTask DisposeAsync() => _database.DisposeAsync();

    [Theory]
    [InlineData("waiting")]
    [InlineData("running")]
    [InlineData("failed")]
    public async Task A_sale_is_kept_while_v1_still_runs_the_customer_s_account(string status)
    {
        await LeaveAsync(Org, Accounts.Business.ToString(), "customer-account", status);

        await SellAsync(0);

        Assert.Equal("1", await _database.OneAsync("SELECT count(*) FROM sale"));
        Assert.Equal("1", await AuditedAsync("sale.accept"));
        Assert.Empty(_shop.Outbox.Jobs.OfType<AccountDue>());
        Assert.Equal($"v1|legacy|{status}", await RunAsync(Org, Accounts.Business.ToString()));
    }

    [Fact]
    public async Task A_sale_takes_over_the_account_run_v1_finished_and_no_other_shop_s()
    {
        var other = Guid.CreateVersion7();
        await _database.RunAsync($"INSERT INTO org (id, name) VALUES ('{other}', 'Other shop')");
        var key = Accounts.Business.ToString();
        await LeaveAsync(Org, key, "customer-account", "completed");
        await LeaveAsync(other, key, "customer-account", "completed");

        await SellAsync(0);

        Assert.Equal(new AccountDue(Org, Accounts.Business), Assert.Single(_shop.Outbox.Jobs.OfType<AccountDue>()));
        Assert.Equal("runwick|start|waiting", await RunAsync(Org, key));
        Assert.Equal("v1|legacy|completed", await RunAsync(other, key));

        await StageAsync(new AccountDue(Org, Accounts.Business));
        Assert.Equal(2, _shop.Outbox.Jobs.OfType<AccountDue>().Count());
    }

    [Theory]
    [InlineData("charge.success", "pending", "waiting", "confirmed")]
    [InlineData("charge.success", "expired", "completed", "confirmed")]
    [InlineData("charge.failed", "pending", "waiting", "failed")]
    public async Task A_settled_charge_v1_asked_for_is_kept(string kind, string was, string run, string now)
    {
        var id = Guid.CreateVersion7();
        await _database.RunAsync(
            $"""
            INSERT INTO payment (id, org_id, branch_id, device_id, cashier_id, reference, amount, phone, network, status)
            VALUES ('{id}', '{Org}', '{Accounts.Register.BranchId}', '{Accounts.Register.DeviceId}', '{Accounts.CashierId}',
              '{id}', 125000, '******4567', 'mtn', '{was}')
            """
        );
        await LeaveAsync(Org, id.ToString(), "momo-payment", run);
        var updates = new MomoUpdates(_shop.Commands, _database.Source);
        var sent = new ProviderEvent(kind, id.ToString(), 125_000, Currency: "GHS");

        Assert.True(await updates.ApplyAsync(sent, "test", default));
        Assert.True(await updates.ApplyAsync(sent, "test", default)); // Paystack repeats events

        Assert.Equal(now, await _database.OneAsync($"SELECT status FROM payment WHERE id = '{id}'"));
        Assert.Equal("1", await _database.OneAsync($"SELECT count(*) FROM payment_event WHERE reference = '{id}'"));
        Assert.Equal("1", await AuditedAsync("payment.webhook.applied"));
        Assert.Empty(_shop.Outbox.Jobs.OfType<MomoMoved>());
        Assert.Equal($"v1|legacy|{run}", await RunAsync(Org, id.ToString()));
    }

    [Theory]
    [InlineData("refund.processed", "processed")]
    [InlineData("refund.failed", "failed")]
    public async Task A_settled_refund_v1_asked_for_is_kept(string kind, string now)
    {
        await _database.RunAsync(
            $"INSERT INTO receipt_block (org_id, device_id, start, \"end\") VALUES ('{Org}', '{Accounts.Register.DeviceId}', 101, 200)"
        );
        for (var sale = 0; sale < Accounts.Sales.Count(); sale++)
            await SellAsync(sale);
        var refunds = new Application.Refunds.RefundAcceptance(_shop.Commands);
        foreach (var refund in Accounts.Refunds.Select(RefundEvents.Decode).Where(r => r.Refund.Tender.Kind != "cash"))
            await refunds.AcceptAsync(Accounts.Register, refund, Accounts.Proof, default);
        var id = _shop.Outbox.Jobs.OfType<MomoRefundMoved>().Single().Id;
        await _database.RunAsync($"UPDATE workflow_run SET engine = NULL, current_step = 'legacy' WHERE instance_id = '{id}'");
        var momo = new MomoRefunds(_shop.Commands, _database.Source);
        var reference = (await momo.ReadAsync(Org, id, default)).Reference;

        Assert.True(await momo.ApplyAsync(new ProviderEvent(kind, reference, 40_000, null, "77"), "test", default));

        Assert.Equal(now, (await momo.ReadAsync(Org, id, default)).Status);
        Assert.Equal("1", await _database.OneAsync($"SELECT count(*) FROM payment_event WHERE kind = '{kind}'"));
        Assert.Equal("1", await AuditedAsync("payment.refund.webhook"));
        Assert.DoesNotContain(_shop.Outbox.Jobs.OfType<MomoRefundMoved>(), j => j.Settled);
        Assert.Equal("v1|legacy|waiting", await RunAsync(Org, id.ToString()));
    }

    [Theory]
    [InlineData("charge", "waiting")]
    [InlineData("charge", "completed")]
    [InlineData("code", "waiting")]
    [InlineData("refund", "waiting")]
    [InlineData("refund", "completed")]
    public async Task Starting_or_steering_a_run_v1_owns_is_still_refused(string what, string status)
    {
        var id = Guid.CreateVersion7();
        await LeaveAsync(Org, id.ToString(), what == "refund" ? "momo-refund" : "momo-payment", status);
        Job job = what == "refund" ? new MomoRefundMoved(Org, id) : new MomoMoved(Org, id.ToString(), new MomoMessage(what));

        var refused = await Assert.ThrowsAsync<RuleException>(() => StageAsync(job));

        Assert.Equal("workflow_exists", refused.Code);
        Assert.DoesNotContain(job, _shop.Outbox.Jobs);
        Assert.Equal($"v1|legacy|{status}", await RunAsync(Org, id.ToString()));
    }

    private Task SellAsync(int sale) => _shop.AcceptAsync(Accounts.Sales.ElementAt(sale), Accounts.Register, Accounts.Proof);

    private Task StageAsync(Job job) => _shop.Commands.RunAsync("test", new CommandContext(job.OrgId, "test"), scope =>
        {
            scope.Stage(job);
            return Task.FromResult(new Outcome<bool>(true, null));
        });

    /// <summary>A run as v1 leaves it: no engine named.</summary>
    private Task LeaveAsync(Guid org, string key, string type, string status) =>
        _database.RunAsync(
            $"""
            INSERT INTO workflow_run (org_id, instance_id, business_key, type, current_step, status)
            VALUES ('{org}', '{key}', '{key}', '{type}', 'legacy', '{status}')
            """
        );

    private Task<string> RunAsync(Guid org, string key) =>
        _database.OneAsync(
            $"""
            SELECT coalesce(engine, 'v1') || '|' || current_step || '|' || status FROM workflow_run
            WHERE org_id = '{org}' AND instance_id = '{key}'
            """
        );

    private Task<string> AuditedAsync(string command) =>
        _database.OneAsync($"SELECT count(*) FROM audit_log WHERE command = '{command}'");
}
