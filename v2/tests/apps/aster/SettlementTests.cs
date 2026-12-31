using Shopper.Contracts;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

public sealed class SettlementTests
{
    private const string Refresh = "/reconciliation/settlements/refresh";
    private const string Started = """{"started":true}""";
    private const string Summary = "SELECT concat_ws('|', amount, fees) FROM settlement";

    [Fact]
    public async Task Four_outages_and_a_restart_leave_one_payout_on_the_fifth_attempt()
    {
        using var provider = new FakePaystack();
        provider.Say("/charge", "success");
        await using var database = await Database.EmptyAsync();
        var (shop, register) = await DemoRegister.CreateAsync(database);
        var cashier = await register.SignInAsync(shop, database, "Efua Mensah", "1234");
        await using var box = await Box.StartAsync(database, provider.Address);
        var payment = new MomoRequest(500_000, "0241234567", "mtn", Guid.CreateVersion7());
        (await box.SendAsync(HttpMethod.Post, "/api/payments/momo", payment, register, cashier.Token)).EnsureSuccessStatusCode();
        await Until.TrueAsync(async () => await database.OneAsync("SELECT status FROM payment") == "confirmed");
        var day = new { day = "2026-10-16" };
        using var browser = new Browser(box.Address);
        await browser.PostAsync("/sign-in", new { email = "efua@makola.test", password = "makola-cashier" });
        Assert.DoesNotContain(Started, await browser.PostAsync(Refresh, day));
        await browser.PostAsync("/sign-out", new { });
        await browser.PostAsync("/sign-in", new { email = "ama@makola.test", password = "makola-owner" });
        Assert.DoesNotContain(Started, await browser.PostAsync(Refresh, day, forged: true));

        var calls = 0;
        provider.Answers["/settlement?status=success&from=2026-10-16&to=2026-10-16&perPage=100&page=1"] = () =>
            ++calls < 5
                ? (503, """{"status":false}""")
                : (
                    200,
                    """{"status":true,"meta":{"page":1,"pageCount":1},"data":[{"id":7,"status":"success","currency":"GHS","settlement_date":"2026-10-16","total_amount":6100,"total_fees":100}]}"""
                );
        provider.Answers["/settlement/7/transactions?perPage=100&page=1"] = () =>
            (
                200,
                """{"status":true,"meta":{"page":1,"pageCount":2},"data":[{"status":"success","reference":"another-shop","amount":1200}]}"""
            );
        provider.Answers["/settlement/7/transactions?perPage=100&page=2"] = () =>
            (
                200,
                $$"""{"status":true,"meta":{"page":2,"pageCount":2},"data":[{"status":"success","reference":"{{payment.Reference}}","amount":5000,"fees":100}]}"""
            );
        Assert.Equal(Started, await browser.PostAsync(Refresh, day));
        await Until.TrueAsync(async () =>
            await database.OneAsync("SELECT count(*) FROM workflow_run WHERE type = 'settlement' AND status = 'waiting'") == "1"
        );
        await box.KillAsync();
        await box.StartAsync();
        await DoneAsync(1);
        Assert.Equal(5, calls);
        Assert.Equal("500000|10000", await database.OneAsync(Summary));
        Assert.Equal("ok", await database.OneAsync("SELECT flag FROM settlement_line"));
        Assert.Equal(Started, await browser.PostAsync(Refresh, day));
        await DoneAsync(2);
        Assert.Equal(6, calls);
        Assert.Equal("500000|10000", await database.OneAsync(Summary));
        Assert.Equal("1", await database.OneAsync("SELECT count(*) FROM settlement_line"));
        Assert.Equal(
            ["bank|490000", "fees|10000", "momo_clearing|-500000"],
            await database.RowsAsync(
                """
                SELECT concat_ws('|', a.system_key, l.amount) FROM journal_line l
                JOIN journal_entry e ON e.id = l.entry_id JOIN ledger_account a ON a.id = l.account_id
                WHERE e.source = 'settlement' AND e.posted_on = '2026-10-16' ORDER BY 1
                """
            )
        );
        Assert.Equal("0", await database.OneAsync("SELECT sum(amount) FROM journal_line"));
        Assert.Equal(
            "2",
            await database.OneAsync("SELECT count(*) FROM audit_log WHERE command = 'payment.settlement.recorded'")
        );

        Task DoneAsync(int runs) =>
            Until.TrueAsync(
                async () =>
                    await database.OneAsync(
                        "SELECT count(*) FROM workflow_run WHERE type = 'settlement' AND status = 'completed'"
                    ) == runs.ToString(),
                () => box.Log,
                100
            );
    }

    [Fact]
    public async Task Five_invalid_payouts_leave_an_audited_failure_without_booking_partial_data()
    {
        using var provider = new FakePaystack();
        provider.Answers["/settlement?"] = () =>
            (
                200,
                """{"status":true,"meta":{"page":1,"pageCount":1},"data":[{"id":7,"status":"success","currency":"GHS","settlement_date":"2026-10-16","total_amount":-500}]}"""
            );
        await using var database = await Database.EmptyAsync();
        await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database, provider.Address);
        using var browser = new Browser(box.Address);
        await browser.PostAsync("/sign-in", new { email = "ama@makola.test", password = "makola-owner" });
        Assert.Equal(Started, await browser.PostAsync(Refresh, new { day = "2026-10-16" }));
        await Until.TrueAsync(
            async () =>
                await database.OneAsync("SELECT count(*) FROM workflow_run WHERE type = 'settlement' AND status = 'failed'")
                == "1",
            () => box.Log,
            80
        );
        Assert.Equal(5, provider.Asked.Count);
        Assert.Equal(
            "invalid_response",
            await database.OneAsync("SELECT payload->>'reason' FROM audit_log WHERE command = 'payment.settlement.failed'")
        );
        Assert.Equal("1", await database.OneAsync("SELECT count(*) FROM audit_log WHERE command = 'payment.settlement.failed'"));
        Assert.Equal("0", await database.OneAsync("SELECT count(*) FROM settlement"));
        Assert.Equal("0", await database.OneAsync("SELECT count(*) FROM journal_entry WHERE source = 'settlement'"));
    }

    [Fact]
    public async Task Only_a_successful_cedi_payout_posts_and_a_short_payment_uses_the_actual_amount()
    {
        using var provider = new FakePaystack();
        provider.Say("/charge", "success");
        await using var database = await Database.EmptyAsync();
        var (shop, register) = await DemoRegister.CreateAsync(database);
        var cashier = await register.SignInAsync(shop, database, "Efua Mensah", "1234");
        await using var box = await Box.StartAsync(database, provider.Address);
        var payment = new MomoRequest(500_000, "0241234567", "mtn", Guid.CreateVersion7());
        (await box.SendAsync(HttpMethod.Post, "/api/payments/momo", payment, register, cashier.Token)).EnsureSuccessStatusCode();
        await Until.TrueAsync(async () => await database.OneAsync("SELECT status FROM payment") == "confirmed");
        using var browser = new Browser(box.Address);
        await browser.PostAsync("/sign-in", new { email = "ama@makola.test", password = "makola-owner" });
        provider.Answers["/settlement/7/transactions?"] = () =>
            (
                200,
                $$"""{"status":true,"meta":{"page":1,"pageCount":1},"data":[{"status":"success","reference":"{{payment.Reference}}","amount":4999,"fees":100}]}"""
            );
        await RefreshAsync("pending", "GHS", 1);
        await RefreshAsync("failed", "GHS", 2);
        await RefreshAsync("success", "NGN", 3);
        Assert.Equal("0", await database.OneAsync("SELECT count(*) FROM settlement"));
        Assert.DoesNotContain(provider.Asked, call => call.Path.Contains("transactions"));
        await RefreshAsync("success", "GHS", 4);
        Assert.Equal("499900|10000", await database.OneAsync(Summary));
        Assert.Equal("amount_mismatch", await database.OneAsync("SELECT flag FROM settlement_line"));
        Assert.Equal(
            "1",
            await database.OneAsync(
                "SELECT count(*) FROM audit_log WHERE command = 'payment.settlement.recorded' AND payload->>'mismatches' = '1'"
            )
        );
        Assert.Equal(
            "489900",
            await database.OneAsync(
                "SELECT l.amount FROM journal_line l JOIN ledger_account a ON a.id = l.account_id WHERE a.system_key = 'bank'"
            )
        );

        async Task RefreshAsync(string status, string currency, int runs)
        {
            provider.Answers["/settlement?"] = () =>
                (
                    200,
                    $$"""{"status":true,"meta":{"page":1,"pageCount":1},"data":[{"id":7,"status":"{{status}}","currency":"{{currency}}","settlement_date":"2026-10-16","total_amount":4899,"total_fees":100}]}"""
                );
            Assert.Equal(Started, await browser.PostAsync(Refresh, new { day = "2026-10-16" }));
            await Until.TrueAsync(
                async () =>
                    await database.OneAsync(
                        "SELECT count(*) FROM workflow_run WHERE type = 'settlement' AND status = 'completed'"
                    ) == runs.ToString(),
                () => box.Log
            );
        }
    }
}
