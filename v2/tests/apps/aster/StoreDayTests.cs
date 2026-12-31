using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

/// <summary>A store's trading day in the real box: opened by an operator, waited out, closed once and handed on.</summary>
public sealed class StoreDayTests
{
    private const string Start = "/reports/days/start";
    private const string Started = """{"started":true}""";
    private const string NotStarted = """{"started":false}""";
    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.UtcNow);

    [Fact]
    public async Task Closed_days_are_anchored_and_settled_once_and_the_next_day_follows()
    {
        using var provider = Paystack();
        await using var database = await Database.EmptyAsync();
        var (_, register) = await DemoRegister.CreateAsync(database);
        var stream = register.Scope.DeviceId;
        await database.RunAsync(
            $"""
            INSERT INTO device_audit (org_id, stream_id, command, app_version, payload, chain_seq, prev_hash, hash)
            SELECT id, '{stream}', 'shift.open', 'test', jsonb_build_object(), n, repeat('0', 64), repeat(n::text, 64)
            FROM org, generate_series(1, 2) n
            """
        );
        var (first, second) = (Today.AddDays(-3), Today.AddDays(-2));
        await database.RunAsync(
            $"UPDATE device SET name = 'Till 1'; UPDATE store SET opens_at = '08:00', closes_at = '20:00' WHERE org_id = '{register.Scope.OrgId}'"
        );
        await using var box = await Box.StartAsync(database, provider.Address);
        using var browser = await OwnerAsync(box);
        var store = await database.OneAsync("SELECT id FROM store");
        Assert.Equal(Started, await browser.PostAsync(Start, new { storeId = store, day = first }));
        await Until.TrueAsync(
            async () =>
                await database.OneAsync($"SELECT count(*) FROM audit_anchor WHERE day <= '{second:yyyy-MM-dd}'") == "4"
                && await database.OneAsync(Settled) is not ("0" or "1"),
            () => box.Log
        );

        Assert.Equal(
            ["closed", "closed"],
            await database.RowsAsync($"SELECT status FROM store_day WHERE day <= '{second:yyyy-MM-dd}'")
        );
        Assert.Equal(
            "1",
            await database.OneAsync($"SELECT count(*) FROM store_day WHERE day = '{Today.AddDays(-1):yyyy-MM-dd}'")
        );
        Assert.Equal(
            ["close", "open", "opened", "reminder"],
            await database.RowsAsync(
                $"SELECT name FROM workflow_step WHERE instance_id = '{Key(register.Scope.OrgId, store, first)}' ORDER BY 1"
            )
        );
        // The anchor is the real head: the row it names carries the same hash, and it is the register's last one.
        Assert.Equal(
            "2",
            await database.OneAsync(
                $"""
                SELECT count(*) FROM audit_anchor a JOIN audit_log l ON l.org_id = a.org_id AND l.chain_seq = a.chain_seq
                  AND l.hash = a.hash WHERE a.stream = 'org' AND a.day <= '{second:yyyy-MM-dd}'
                """
            )
        );
        Assert.Equal(
            "2|" + new string('2', 64),
            await database.OneAsync(
                $"SELECT chain_seq || '|' || hash FROM audit_anchor WHERE stream = '{stream}' AND day = '{first:yyyy-MM-dd}'"
            )
        );

        // The next day can open while we retry. Each closed day must still have exactly one opening.
        var openings = $"""
            SELECT payload->>'day' FROM audit_log
            WHERE command = 'store-day.open' AND payload->>'storeId' = '{store}' AND payload->>'day' <= '{second:yyyy-MM-dd}'
            ORDER BY 1
            """;
        string[] expected = [$"{first:yyyy-MM-dd}", $"{second:yyyy-MM-dd}"];
        Assert.Equal(expected, await database.RowsAsync(openings));
        Assert.Equal(NotStarted, await browser.PostAsync(Start, new { storeId = store, day = first }));
        Assert.Equal(expected, await database.RowsAsync(openings));
        Assert.Equal("2", await database.OneAsync($"SELECT count(*) FROM audit_anchor WHERE day = '{first:yyyy-MM-dd}'"));
    }

    [Fact]
    public async Task A_box_killed_during_the_day_closes_the_doors_once_after_it_returns()
    {
        await using var database = await Database.EmptyAsync();
        var (_, register) = await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        using var browser = await OwnerAsync(box);
        var store = await database.OneAsync("SELECT id FROM store");
        await database.RunAsync(
            "UPDATE store SET opens_at = '00:00', closes_at = least((now() AT TIME ZONE 'UTC')::time + interval '6 seconds', '23:59:59')"
        );
        Assert.Equal(Started, await browser.PostAsync(Start, new { storeId = store, day = Today }));
        await Until.TrueAsync(async () => await database.OneAsync("SELECT status FROM store_day") == "open", () => box.Log);
        await box.KillAsync();
        Assert.Equal("0", await database.OneAsync(Reminders));
        await box.StartAsync();
        await Until.TrueAsync(async () => await database.OneAsync(Reminders) == "1", () => box.Log, 60);

        Assert.Equal(
            "True",
            await database.OneAsync(
                "SELECT (a.created_at AT TIME ZONE 'UTC')::time >= s.closes_at FROM audit_log a, store s WHERE a.command = 'store-day.reminder'"
            )
        );
        Assert.Equal("1", await database.OneAsync("SELECT count(*) FROM audit_log WHERE command = 'store-day.opened'"));
        // Midnight has not passed, so the day is still open and nothing is anchored, settled or sent.
        Assert.Equal("open", await database.OneAsync("SELECT status FROM store_day"));
        Assert.Equal("0", await database.OneAsync("SELECT count(*) FROM audit_anchor"));
        Assert.Equal(
            "waiting|reminder",
            await database.OneAsync(
                $"SELECT status || '|' || current_step FROM workflow_run WHERE instance_id = '{Key(register.Scope.OrgId, store, Today)}'"
            )
        );
    }

    [Fact]
    public async Task A_day_the_older_app_runs_and_another_shop_s_store_are_left_alone()
    {
        await using var database = await Database.EmptyAsync();
        var (_, register) = await DemoRegister.CreateAsync(database);
        var (other, day) = (Guid.CreateVersion7(), Today.AddDays(-3));
        var store = await database.OneAsync("SELECT id FROM store");
        var key = Key(register.Scope.OrgId, store, day);
        await database.RunAsync(
            $"""
            INSERT INTO workflow_run (org_id, instance_id, business_key, type, current_step, status)
              VALUES ('{register.Scope.OrgId}', '{key}', '{key}', 'store-day', 'open', 'waiting');
            WITH o AS (INSERT INTO org (name) VALUES ('Another shop') RETURNING id)
              INSERT INTO store (id, org_id, name) SELECT '{other}', id, 'Kaneshie' FROM o;
            """
        );
        await using var box = await Box.StartAsync(database);
        using var browser = await OwnerAsync(box);
        Assert.Equal(NotStarted, await browser.PostAsync(Start, new { storeId = store, day }));
        Assert.DoesNotContain(Started, await browser.PostAsync(Start, new { storeId = other, day }));
        Assert.DoesNotContain(Started, await browser.PostAsync(Start, new { storeId = store, day = Today.AddDays(-60) }));
        await browser.PostAsync("/sign-out", new { });
        await browser.PostAsync("/sign-in", new { email = "efua@makola.test", password = "makola-cashier" });
        Assert.DoesNotContain(Started, await browser.PostAsync(Start, new { storeId = store, day = Today }));

        Assert.Equal("0", await database.OneAsync("SELECT count(*) FROM store_day"));
        Assert.Equal("0", await database.OneAsync("SELECT count(*) FROM runwick.wf_runs"));
        Assert.Equal("open", await database.OneAsync($"SELECT current_step FROM workflow_run WHERE instance_id = '{key}'"));
    }

    private const string Settled = "SELECT count(*) FROM workflow_run WHERE type = 'settlement' AND status = 'completed'";
    private const string Reminders = "SELECT count(*) FROM audit_log WHERE command = 'store-day.reminder'";

    private static string Key(Guid org, string store, DateOnly day) => $"store-day_{org}_{store}_{day:yyyy-MM-dd}";

    private static FakePaystack Paystack()
    {
        var provider = new FakePaystack();
        provider.Answers["/settlement?"] = () => (200, """{"status":true,"meta":{"page":1,"pageCount":1},"data":[]}""");
        return provider;
    }

    private static async Task<Browser> OwnerAsync(Box box)
    {
        var browser = new Browser(box.Address);
        await browser.PostAsync("/sign-in", new { email = "ama@makola.test", password = "makola-owner" });
        return browser;
    }
}
