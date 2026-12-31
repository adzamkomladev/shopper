using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

/// <summary>Monthly statements in the real box: a missed run is made up once, and nothing is sent from here.</summary>
public sealed class StatementScheduleTests
{
    private const string Schedule = "/customers/statements/schedule";
    private const string Started = """{"started":true}""";
    private static readonly DateOnly Month = new(DateTime.UtcNow.Year, DateTime.UtcNow.Month, 1);
    private static readonly string LastMonth = $"{Month.AddMonths(-1):yyyy-MM-dd}";
    private static readonly string Generated =
        $"SELECT count(*) FROM statement_delivery WHERE status = 'queued' AND period_from = '{LastMonth}'";

    [Fact]
    public async Task A_missed_month_is_made_up_once_for_customers_who_owe_and_survives_a_restart()
    {
        await using var database = await Database.EmptyAsync();
        await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        // The older app last sent three months ago. Esi owes money and has an email; Kofi's account never moved.
        await database.RunAsync(
            $"""
            UPDATE customer SET email = 'esi@chopbar.test' WHERE name = 'Esi Quaye';
            INSERT INTO credit_entry (org_id, customer_id, kind, amount, reason, occurred_at)
              SELECT org_id, id, 'transfer', 1000000, 'opening', now() - interval '95 days' FROM customer WHERE name = 'Esi Quaye';
            INSERT INTO statement_delivery (org_id, customer_id, channel, period_from, period_to, status)
              SELECT org_id, id, 'sms', '{Month.AddMonths(-4):yyyy-MM-dd}', '{Month.AddMonths(-3).AddDays(-1):yyyy-MM-dd}', 'sent'
              FROM customer WHERE name = 'Esi Quaye';
            """
        );
        using var browser = new Browser(box.Address);
        var monthly = Form("monthly", ["sms", "email"]);
        await browser.PostAsync("/sign-in", new { email = "efua@makola.test", password = "makola-cashier" });
        Assert.DoesNotContain(Started, await browser.PostAsync(Schedule, monthly));
        await browser.PostAsync("/sign-out", new { });
        await browser.PostAsync("/sign-in", new { email = "ama@makola.test", password = "makola-owner" });
        Assert.DoesNotContain(Started, await browser.PostAsync(Schedule, Form("monthly", [])));
        Assert.DoesNotContain(Started, await browser.PostAsync(Schedule, Form("monthly", ["post"])));
        Assert.Equal("off", await database.OneAsync("SELECT statement_schedule FROM org"));

        Assert.Equal(Started, await browser.PostAsync(Schedule, monthly));
        await Until.TrueAsync(async () => await database.OneAsync(Generated) == "2", () => box.Log);
        Assert.Equal(
            ["email|Esi Quaye|Ama Owusu", "sms|Esi Quaye|Ama Owusu"],
            await database.RowsAsync(
                $"""
                SELECT concat_ws('|', d.channel, c.name, u.name) FROM statement_delivery d JOIN customer c ON c.id = d.customer_id
                JOIN statement_link l ON l.id = d.link_id AND l.customer_id = d.customer_id AND l.period_to = d.period_to
                  AND l.expires_at > now() + interval '29 days'
                JOIN "user" u ON u.id = l.created_by WHERE d.period_from = '{LastMonth}' ORDER BY 1
                """
            )
        );
        var before = await StateAsync();
        await box.KillAsync();
        await box.StartAsync();
        // Another wake of the same schedule finds the month done and keeps the one workflow.
        Assert.Equal(Started, await browser.PostAsync(Schedule, monthly));
        await Task.Delay(2_000);
        Assert.Equal(before, await StateAsync());

        // Off means off: the workflow sleeps and nothing further is generated.
        Assert.Equal(Started, await browser.PostAsync(Schedule, Form("off", [])));
        await Task.Delay(1_000);
        Assert.Equal(before, await StateAsync());
        Assert.Equal("3", await database.OneAsync("SELECT count(*) FROM audit_log WHERE command = 'statement.settings.set'"));

        async Task<string> StateAsync() =>
            await database.OneAsync(
                """
                SELECT concat_ws('|', (SELECT count(*) FROM statement_delivery), (SELECT count(*) FROM statement_link),
                  (SELECT count(*) FROM audit_log WHERE command = 'statement.generate'), (SELECT count(*) FROM runwick.wf_runs))
                """
            );
    }

    [Fact]
    public async Task One_statement_made_by_hand_does_not_cancel_the_month_for_everyone_else()
    {
        await using var database = await Database.EmptyAsync();
        await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        // Both owe money. Only Kofi already has last month's statement.
        await database.RunAsync(
            $"""
            INSERT INTO credit_entry (org_id, customer_id, kind, amount, reason, occurred_at)
              SELECT org_id, id, 'transfer', 1000000, 'opening', now() - interval '95 days' FROM customer
              WHERE name IN ('Esi Quaye', 'Kofi Asare');
            INSERT INTO statement_delivery (org_id, customer_id, channel, period_from, period_to, status)
              SELECT org_id, id, 'sms', '{LastMonth}', '{Month.AddDays(
                -1
            ):yyyy-MM-dd}', 'sent' FROM customer WHERE name = 'Kofi Asare';
            """
        );
        using var browser = new Browser(box.Address);
        await browser.PostAsync("/sign-in", new { email = "ama@makola.test", password = "makola-owner" });
        Assert.Equal(Started, await browser.PostAsync(Schedule, Form("monthly", ["sms"])));
        await Until.TrueAsync(async () => await database.OneAsync(Generated) == "1", () => box.Log);
        Assert.Equal(
            ["Esi Quaye|queued", "Kofi Asare|sent"],
            await database.RowsAsync(
                """
                SELECT concat_ws('|', c.name, d.status) FROM statement_delivery d JOIN customer c ON c.id = d.customer_id ORDER BY 1
                """
            )
        );
    }

    [Fact]
    public async Task A_schedule_the_older_app_left_on_does_not_start_by_itself()
    {
        await using var database = await Database.EmptyAsync();
        await DemoRegister.CreateAsync(database);
        await database.RunAsync("UPDATE org SET statement_schedule = 'monthly', statement_channels = ARRAY['sms']");
        await using var box = await Box.StartAsync(database);
        await Task.Delay(1_500);
        Assert.Equal("0", await database.OneAsync("SELECT count(*) FROM runwick.wf_runs"));
        Assert.Equal("0", await database.OneAsync("SELECT count(*) FROM statement_delivery"));
    }

    private static object Form(string schedule, string[] channels) =>
        new
        {
            schedule,
            day = 1,
            channels,
            minBalance = "5",
        };
}
