using Shopper.Persistence.Commands;
using Shopper.Tests.Support;

namespace Shopper.Tests.Server;

/// <summary>Interest and lapsed points through the real worker: nobody asks for them, and nothing is posted twice.</summary>
public sealed class AccountWorkflowTests
{
    [Fact]
    public async Task An_entry_starts_the_account_s_workflow_and_a_later_one_wakes_it()
    {
        await using var database = await Database.CreateAsync(Accounts.Dump);
        using var paystack = new FakePaystack();
        await using var worker = await MomoWorker.StartAsync(database, paystack);
        var (org, customer) = (Accounts.Register.OrgId, Accounts.Business);
        await database.RunAsync(
            $"""
            UPDATE org SET credit_interest_bps = 300, credit_terms_days = 30, loyalty_enabled = true, loyalty_earn_bps = 100,
              loyalty_point_value = 100, loyalty_expiry_days = 365;
            INSERT INTO credit_entry (id, org_id, customer_id, kind, amount, reason, occurred_at) VALUES
              ('{Guid.CreateVersion7()}', '{org}', '{customer}', 'transfer', 1000000, 'opening', now() - interval '95 days');
            """
        );
        await worker.StageAsync(new AccountDue(org, customer));

        // Owed since 65 days ago, so two or three firsts of a month have passed, and never the same one twice.
        await Until.TrueAsync(async () => int.Parse(await CountAsync("credit_entry", "interest")) >= 2);
        var months = await CountAsync("credit_entry", "interest");
        Assert.Equal(months, await database.OneAsync("SELECT count(DISTINCT period) FROM credit_entry WHERE kind = 'interest'"));

        // Asleep until next month now. Points that already lapsed are found because their entry wakes it.
        await database.RunAsync(
            $"""
            INSERT INTO loyalty_entry (id, org_id, customer_id, reason, points, rate_bps, point_value, occurred_at) VALUES
              ('{Guid.CreateVersion7()}', '{org}', '{customer}', 'earn', 70, 100, 100, now() - interval '400 days');
            """
        );
        await worker.StageAsync(new AccountDue(org, customer));
        await Until.TrueAsync(async () => await CountAsync("loyalty_entry", "expire") == "1");
        await worker.StageAsync(new AccountDue(org, customer));
        await Task.Delay(1_500);

        Assert.Equal("1", await CountAsync("loyalty_entry", "expire"));
        Assert.Equal(months, await CountAsync("credit_entry", "interest"));
        Assert.Equal("1", await database.OneAsync("SELECT count(*) FROM runwick.wf_runs"));
        Assert.Equal("0", await database.OneAsync("SELECT coalesce(sum(amount), 0) FROM journal_line"));

        Task<string> CountAsync(string table, string kind) =>
            database.OneAsync(
                $"SELECT count(*) FROM {table} WHERE '{kind}' IN ({(table == "credit_entry" ? "kind" : "reason")}::text)"
            );
    }
}
