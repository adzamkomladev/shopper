using System.Text.Json.Nodes;
using Shopper.Application.Archives;
using Shopper.Domain;
using Shopper.Persistence.Commands;
using Shopper.Tests.Support;

namespace Shopper.Tests.Server;

/// <summary>An hour of accepted tax documents is bundled once, in order, with its bytes.</summary>
public sealed class FiscalArchiveTests
{
    private static readonly DateTimeOffset Hour = new(2026, 7, 1, 10, 0, 0, TimeSpan.Zero);
    private const string Docs = "SELECT id FROM fiscal_doc ORDER BY id";

    [Fact]
    public async Task Accepted_documents_are_bundled_once_in_order_with_their_bytes()
    {
        await using var database = await Database.CreateAsync();
        var (context, store) = await ShopAsync(database);
        var docs = await database.RowsAsync(Docs);
        // Accepted in the reverse of their ids; one more is accepted after the hour and one never is.
        await AcceptAsync(database, docs[0], "2026-07-01T10:40:00Z");
        await AcceptAsync(database, docs[1], "2026-07-01T10:20:00Z");
        await AcceptAsync(database, docs[2], "2026-07-01T11:00:00Z");
        using var paystack = new FakePaystack();
        await using (var worker = await MomoWorker.StartAsync(database, paystack))
        {
            var archives = new FiscalArchives(worker.Commands);
            await archives.RequestAsync(context, store, Hour, default);
            await archives.RequestAsync(context, store, Hour, default);
            await worker.StageAsync(new FiscalHourDue(context.OrgId, store, Hour));
            await Until.TrueAsync(async () => await RunsAsync(database, "completed") == "1");
        }

        await using (var restarted = await MomoWorker.StartAsync(database, paystack))
        {
            await restarted.StageAsync(new FiscalHourDue(context.OrgId, store, Hour));
            await Task.Delay(1_500);
            // Redelivery of the step itself answers with what it saved.
            await new FiscalArchives(restarted.Commands).ArchiveAsync(context, store, Hour, default);
        }

        Assert.Equal("1", await database.OneAsync("SELECT count(*) FROM fiscal_archive"));
        Assert.Equal($"fiscal/{store}/2026/07/01/10.jsonl", await database.OneAsync("SELECT key FROM fiscal_archive"));
        var text = await database.OneAsync(
            """
            SELECT convert_from(f.content, 'UTF8') FROM archive_file f
            JOIN fiscal_archive a ON a.org_id = f.org_id AND a.key = f.key AND a.sha256 = f.sha256 AND a.bytes = f.bytes
            """
        );
        var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => JsonNode.Parse(l)!).ToList();
        Assert.Equal([docs[1], docs[0]], lines.Select(l => l["id"]!.GetValue<string>()));
        Assert.Equal("sig+1/=", lines[0]["signature"]!.GetValue<string>());
        Assert.Equal("2026-07-01T10:20:00.000Z", lines[0]["acceptedAt"]!.GetValue<string>());
        Assert.Equal("2", await database.OneAsync("SELECT count(*) FROM fiscal_doc WHERE archive_id IS NOT NULL"));
        Assert.Equal("1", await database.OneAsync("SELECT count(*) FROM audit_log WHERE command = 'fiscal.archive'"));
        Assert.Equal("1", await database.OneAsync("SELECT count(*) FROM audit_log WHERE command = 'fiscal.archive.requested'"));
        await Assert.ThrowsAsync<Npgsql.PostgresException>(() => database.RunAsync("DELETE FROM archive_file"));
    }

    [Fact]
    public async Task A_document_accepted_late_falls_into_the_next_bundle()
    {
        await using var database = await Database.CreateAsync();
        var (context, store) = await ShopAsync(database);
        var docs = await database.RowsAsync(Docs);
        var archives = new FiscalArchives(new CommandRunner(database.Source, new NoJobs()));
        await AcceptAsync(database, docs[0], "2026-07-01T10:10:00Z");
        await archives.ArchiveAsync(context, store, Hour, default);
        await AcceptAsync(database, docs[1], "2026-07-01T10:50:00Z");
        await archives.ArchiveAsync(context, store, Hour, default);
        await archives.ArchiveAsync(context, store, Hour.AddHours(1), default);
        await archives.ArchiveAsync(context, store, Hour.AddHours(2), default);

        Assert.Equal(["1", "1"], await database.RowsAsync("SELECT doc_count FROM fiscal_archive ORDER BY hour"));
        Assert.Equal(
            "2",
            await database.OneAsync("SELECT count(DISTINCT archive_id) FROM fiscal_doc WHERE archive_id IS NOT NULL")
        );
    }

    [Fact]
    public async Task Another_shop_s_store_and_a_broken_hour_are_refused()
    {
        await using var database = await Database.CreateAsync();
        var (context, store) = await ShopAsync(database);
        var archives = new FiscalArchives(new CommandRunner(database.Source, new NoJobs()));
        var other = Guid.CreateVersion7();
        await database.RunAsync($"INSERT INTO org (id, name) VALUES ('{other}', 'Other shop')");

        var foreign = await Assert.ThrowsAsync<RuleException>(() =>
            archives.RequestAsync(context with { OrgId = other }, store, Hour, default)
        );
        var broken = await Assert.ThrowsAsync<RuleException>(() =>
            archives.RequestAsync(context, store, Hour.AddMinutes(5), default)
        );

        Assert.Equal(("NOT_FOUND", "INVALID_EVENT"), (foreign.Code, broken.Code));
        Assert.Equal("0", await RunsAsync(database, "running"));
    }

    private static async Task<(CommandContext, Guid)> ShopAsync(Database database)
    {
        var org = Guid.Parse(await database.OneAsync("SELECT DISTINCT org_id FROM fiscal_doc"));
        return (new CommandContext(org, "test"), Guid.Parse(await database.OneAsync("SELECT DISTINCT store_id FROM fiscal_doc")));
    }

    private static Task AcceptAsync(Database database, string id, string at) =>
        database.RunAsync(
            $"UPDATE fiscal_doc SET status = 'accepted', signature = 'sig+1/=', sdc_counter = 7, signed_at = '{at}', accepted_at = '{at}' WHERE id = '{id}'"
        );

    private static Task<string> RunsAsync(Database database, string status) =>
        database.OneAsync($"SELECT count(*) FROM workflow_run WHERE type = 'fiscal-archive' AND status = '{status}'");
}

/// <summary>For a command whose announcements the test does not follow.</summary>
internal sealed class NoJobs : IJobOutbox
{
    public Task StageAsync(Job job, Npgsql.NpgsqlTransaction transaction, CancellationToken ct) => Task.CompletedTask;
}
