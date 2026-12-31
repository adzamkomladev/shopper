using Shopper.Application.Archives;
using Shopper.Tests.Server;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

/// <summary>The real box keeps sending after its database fails for a while, and bundles what an earlier run left behind.</summary>
public sealed class FiscalRecoveryTests
{
    private const string Waiting = "SELECT count(*) FROM fiscal_doc WHERE status <> 'accepted'";

    /// <summary>Runwick gives up on a step after three tries. The lane must not: it waits, then asks by the same number.</summary>
    [Fact]
    public async Task A_database_that_fails_more_than_three_times_only_delays_the_lane()
    {
        using var sdc = new FakeSdc();
        await using var database = await Database.CreateAsync();
        var recorded = await database.RowsAsync("SELECT invoice_number FROM fiscal_doc ORDER BY seq");
        // A sequence keeps counting when the failed transaction is undone.
        await database.RunAsync(
            """
            CREATE SEQUENCE failure;
            CREATE FUNCTION fail_settle() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
              IF nextval('failure') <= 4 THEN RAISE EXCEPTION 'canceling statement due to lock timeout' USING ERRCODE = '55P03'; END IF;
              RETURN NEW;
            END $$;
            CREATE TRIGGER fail_settle BEFORE UPDATE ON fiscal_doc FOR EACH ROW
              WHEN (NEW.status = 'accepted' AND OLD.status = 'submitted') EXECUTE FUNCTION fail_settle();
            """
        );
        await using var box = await Box.StartAsync(database);
        await box.KillAsync();
        box.Sdc = sdc.Address;
        await box.StartAsync();

        await Until.TrueAsync(async () => await database.OneAsync(Waiting) == "0", () => box.Log, 150);

        Assert.Equal(recorded, sdc.Signed);
        Assert.Equal([.. Enumerable.Repeat(recorded[0], 4), .. recorded], sdc.Arrivals.Select(a => a.Invoice));
        Assert.NotEqual("0", await database.OneAsync("SELECT count(*) FROM workflow_run WHERE type = 'fiscal-archive'"));
    }

    [Fact]
    public async Task Starting_the_box_bundles_accepted_documents_that_have_no_archive()
    {
        await using var database = await Database.CreateAsync();
        await AcceptAsync(database, "2026-07-01T10:20:00Z");
        // No SDC is set up: what was signed before still has to be kept.
        await using var box = await Box.StartAsync(database);

        await Until.TrueAsync(async () => await database.OneAsync("SELECT count(*) FROM fiscal_archive") == "1", () => box.Log);

        Assert.Equal(
            "2026070110",
            await database.OneAsync("SELECT to_char(hour AT TIME ZONE 'UTC', 'YYYYMMDDHH24') FROM fiscal_archive")
        );
        Assert.Equal("0", await database.OneAsync("SELECT count(*) FROM fiscal_doc WHERE archive_id IS NULL"));
        Assert.Equal("1", await database.OneAsync("SELECT count(*) FROM archive_file"));
    }

    /// <summary>v1 no longer runs, so the hour it had begun would never be bundled. The hour now under way takes it.</summary>
    [Fact]
    public async Task Documents_of_an_hour_v1_owns_go_into_the_present_hour()
    {
        await using var database = await Database.CreateAsync();
        await AcceptAsync(database, "2026-07-01T10:20:00Z");
        var org = Guid.Parse(await database.OneAsync("SELECT DISTINCT org_id FROM fiscal_doc"));
        var store = Guid.Parse(await database.OneAsync("SELECT DISTINCT store_id FROM fiscal_doc"));
        var legacy = FiscalArchives.Key(org, store, new DateTimeOffset(2026, 7, 1, 10, 0, 0, TimeSpan.Zero));
        await FiscalArchiveStartTests.OwnByV1Async(database, legacy);
        var before = DateTimeOffset.UtcNow;

        await using var box = await Box.StartAsync(database);

        var claimed = await database.OneAsync(
            "SELECT instance_id FROM workflow_run WHERE type = 'fiscal-archive' AND engine = 'runwick'"
        );
        Assert.Contains(claimed, new[] { before, DateTimeOffset.UtcNow }.Select(at => FiscalArchives.Key(org, store, at)));
        Assert.Equal(
            "waiting",
            await database.OneAsync($"SELECT status FROM workflow_run WHERE instance_id = '{legacy}' AND engine IS NULL")
        );
    }

    private static Task AcceptAsync(Database database, string at) =>
        database.RunAsync(
            $"UPDATE fiscal_doc SET status = 'accepted', signature = 'sig', sdc_counter = 7, signed_at = '{at}', accepted_at = '{at}'"
        );
}
