using Shopper.Application.Archives;
using Shopper.Application.Fiscal;
using Shopper.Persistence.Commands;
using Shopper.Tests.Support;

namespace Shopper.Tests.Server;

/// <summary>A signature starts the bundle of its own hour, and never fails because v1 started that bundle first.</summary>
public sealed class FiscalArchiveStartTests : RefundShop
{
    private const string Hours = "SELECT DISTINCT date_trunc('hour', accepted_at, 'UTC') AS hour FROM fiscal_doc";
    private static readonly CommandContext Context = new(Accounts.Register.OrgId, "test");
    private static readonly Guid Store = Accounts.Register.StoreId;
    private readonly FakeSdc _sdc = new();

    [Fact]
    public async Task Every_hour_with_a_signature_gets_one_bundle()
    {
        await DrainAsync();

        var hours = await Database.RowsAsync($"SELECT to_char(hour, 'YYYYMMDDHH24') FROM ({Hours}) h ORDER BY hour");
        // The test server's own time zone must not move the hour.
        var staged = Archives().Select(a => a.Hour).Order().ToList();
        Assert.Equal(hours.Count, staged.Count);
        Assert.All(staged, hour => Assert.Equal((TimeSpan.Zero, 0L), (hour.Offset, hour.Ticks % TimeSpan.TicksPerHour)));
        Assert.All(staged, hour => Assert.InRange(DateTimeOffset.UtcNow - hour, TimeSpan.Zero, TimeSpan.FromHours(2)));
        Assert.Equal(staged.Select(hour => FiscalArchives.Key(Context.OrgId, Store, hour)), await RunsAsync("runwick"));
    }

    [Fact]
    public async Task A_rejected_document_starts_no_bundle()
    {
        _sdc.Fault = _ => "422";
        await DrainAsync();
        Assert.Equal(["rejected"], (await Database.RowsAsync("SELECT status FROM fiscal_doc")).Distinct());
        Assert.Empty(Archives());
    }

    [Fact]
    public async Task An_hour_v1_owns_is_skipped_and_its_signatures_are_kept()
    {
        var now = DateTimeOffset.UtcNow;
        // The next hour too, in case it begins during the test.
        foreach (var hour in new[] { now, now.AddHours(1) })
            await OwnByV1Async(Database, FiscalArchives.Key(Context.OrgId, Store, hour));

        await DrainAsync();

        Assert.Equal(["accepted"], (await Database.RowsAsync("SELECT status FROM fiscal_doc")).Distinct());
        Assert.Equal(5, _sdc.Arrivals.Count);
        Assert.Equal("5", await Database.OneAsync("SELECT count(*) FROM store_change WHERE entity = 'fiscal-doc'"));
        Assert.Empty(Archives());
        Assert.Empty(await RunsAsync("runwick"));
    }

    internal static Task OwnByV1Async(Database database, string key) =>
        database.RunAsync(
            $"""
            INSERT INTO workflow_run (org_id, instance_id, business_key, type, current_step, status)
            SELECT DISTINCT org_id, '{key}', '{key}', 'fiscal-archive', 'start', 'waiting' FROM fiscal_doc
            """
        );

    public override async ValueTask DisposeAsync()
    {
        _sdc.Dispose();
        await base.DisposeAsync();
    }

    private IEnumerable<FiscalHourDue> Archives() => Shop.Outbox.Jobs.OfType<FiscalHourDue>();

    private Task<List<string>> RunsAsync(string engine) =>
        Database.RowsAsync(
            $"SELECT instance_id FROM workflow_run WHERE type = 'fiscal-archive' AND engine = '{engine}' ORDER BY instance_id"
        );

    private async Task DrainAsync()
    {
        var lane = new FiscalLane(Shop.Commands, Database.Source, new Sdc(_sdc.Settings));
        while ((await lane.SubmitNextAsync(Context, Store, default)).State != FiscalTurn.Idle) { }
    }
}
