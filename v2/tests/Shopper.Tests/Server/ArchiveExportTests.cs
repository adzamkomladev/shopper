using System.Text.Json.Nodes;
using Shopper.Application.Archives;
using Shopper.Domain;
using Shopper.Persistence.Commands;
using Shopper.Tests.Support;

namespace Shopper.Tests.Server;

/// <summary>An export lists every row the shop owns, says what it could not find, and never calls itself ready.</summary>
public sealed class ArchiveExportTests
{
    [Fact]
    public async Task A_request_saves_one_inventory_across_duplicates_and_a_restart()
    {
        await using var database = await Database.CreateAsync();
        var context = await OwnerAsync(database);
        await database.RunAsync(
            $"""
            INSERT INTO asset (org_id, purpose, visibility, bucket, key, file_name, content_type, size_bytes, sha256)
            VALUES ('{context.OrgId}', 'product_image', 'private', 'receipts', 'images/milk.png', 'kofi-id-card.png', 'image/png', 4,
              '{new string('a', 64)}')
            """
        );
        var job = Guid.CreateVersion7();
        using var paystack = new FakePaystack();
        await using (var worker = await MomoWorker.StartAsync(database, paystack))
        {
            var exports = new ArchiveExports(worker.Commands, database.Source);
            await exports.RequestAsync(context, job, default);
            await exports.RequestAsync(context, job, default);
            await Until.TrueAsync(async () => await StatusAsync(database, job) == "inventoried");
        }
        var before = await database.OneAsync("SELECT sha256 FROM archive_file");
        await using (var restarted = await MomoWorker.StartAsync(database, paystack))
        {
            await restarted.StageAsync(new ExportRequested(context.OrgId, job));
            await Task.Delay(1_500);
            await new ArchiveExports(restarted.Commands, database.Source).AttemptAsync(context, job, 1, default);
        }

        Assert.Equal(before, await database.OneAsync("SELECT sha256 FROM archive_file"));
        Assert.Equal("1", await database.OneAsync("SELECT count(*) FROM audit_log WHERE command = 'export.archive.start'"));
        Assert.Equal("1", await database.OneAsync("SELECT count(*) FROM audit_log WHERE command = 'export.archive.inventory'"));
        // No signed file exists, so nothing that reads the job may take it for one.
        Assert.Equal(
            "t",
            await database.OneAsync(
                "SELECT CASE WHEN completed_at IS NULL AND manifest_sha256 IS NULL AND bytes = 0 AND missing_blobs = 1 THEN 't' ELSE 'f' END FROM export_job"
            )
        );
        var inventory = JsonNode.Parse(await database.OneAsync("SELECT convert_from(content, 'UTF8') FROM archive_file"))!;
        Assert.Equal(await database.OneAsync("SELECT count(*) FROM sale"), inventory["tables"]!["sale"]!["rows"]!.ToString());
        Assert.Null(inventory["tables"]!["cashier_pin"]);
        Assert.Null(inventory["tables"]!["archive_key"]);
        Assert.Equal("images/milk.png", inventory["missing_blobs"]![0]!.GetValue<string>());
        Assert.DoesNotContain("milk.png", await database.OneAsync("SELECT string_agg(payload::text, '') FROM audit_log"));
    }

    [Fact]
    public async Task The_same_rows_always_make_the_same_inventory_and_every_exclusion_is_a_real_table()
    {
        await using var database = await Database.CreateAsync();
        var context = await OwnerAsync(database);
        var first = await ArchiveInventory.BuildAsync(database.Source, context, default);
        var second = await ArchiveInventory.BuildAsync(database.Source, context, default);
        await database.RunAsync("UPDATE product SET name = name || '!' WHERE id = (SELECT id FROM product ORDER BY id LIMIT 1)");
        var changed = await ArchiveInventory.BuildAsync(database.Source, context, default);

        Assert.Equal(first.Json, second.Json);
        Assert.NotEqual(first.Json, changed.Json);
        Assert.Equal(first.Rows, changed.Rows);
        var tables = await database.RowsAsync("SELECT table_name FROM information_schema.tables WHERE table_schema = 'public'");
        Assert.Empty(ArchiveInventory.Excluded.Concat(ArchiveInventory.Hidden.Keys).Except(tables));
    }

    /// <summary>v1 kept its bundles in its own blob store, so an upgraded shop has the rows without the bytes.</summary>
    [Fact]
    public async Task A_fiscal_bundle_is_missing_until_its_exact_bytes_are_here()
    {
        await using var database = await Database.CreateAsync();
        var context = await OwnerAsync(database);
        const string good = "fiscal/store/2026/07/01/10.jsonl";
        const string cut = "fiscal/store/2026/07/01/11.jsonl";
        await database.RunAsync(
            $"""
            INSERT INTO fiscal_archive (org_id, store_id, hour, key, doc_count, sha256, bytes)
            SELECT s.org_id, s.id, b.hour, b.key, 1, encode(sha256('signed'), 'hex'), b.bytes
            FROM (SELECT * FROM store WHERE org_id = '{context.OrgId}' ORDER BY id LIMIT 1) s,
              (VALUES ('2026-07-01T10:00:00Z'::timestamptz, '{good}', 6), ('2026-07-01T11:00:00Z', '{cut}', 7)) b (hour, key, bytes)
            """
        );
        Assert.Equal([good, cut], await MissingAsync());

        await SaveAsync("blobs/" + good);
        Assert.Equal([good, cut], await MissingAsync());
        await SaveAsync(good);
        // Bytes of another size than the row registered are not the bundle.
        await SaveAsync(cut);
        Assert.Equal([cut], await MissingAsync());

        async Task<string[]> MissingAsync()
        {
            var inventory = await ArchiveInventory.BuildAsync(database.Source, context, default);
            var keys = JsonNode.Parse(inventory.Json)!["missing_blobs"]!.AsArray().Select(k => k!.GetValue<string>()).ToArray();
            Assert.Equal(keys.Length, inventory.Missing);
            return keys;
        }

        Task SaveAsync(string key) =>
            database.RunAsync(
                $"""
                INSERT INTO archive_file (org_id, key, content, sha256, bytes)
                VALUES ('{context.OrgId}', '{key}', 'signed', encode(sha256('signed'), 'hex'), 6)
                """
            );
    }

    [Fact]
    public async Task Another_shop_an_unpermitted_person_and_a_second_export_are_refused()
    {
        await using var database = await Database.CreateAsync();
        var context = await OwnerAsync(database);
        var exports = new ArchiveExports(new CommandRunner(database.Source, new NoJobs()), database.Source);
        var other = Guid.CreateVersion7();
        await database.RunAsync($"INSERT INTO org (id, name) VALUES ('{other}', 'Other shop')");
        var job = Guid.CreateVersion7();
        await exports.RequestAsync(context, job, default);

        Assert.Equal("CONFLICT", await RefusedAsync(context, Guid.CreateVersion7()));
        Assert.Equal("FORBIDDEN", await RefusedAsync(context with { OrgId = other }, job));
        Assert.Equal("FORBIDDEN", await RefusedAsync(context with { ActorId = null }, Guid.CreateVersion7()));
        // A run that names another shop's job finds nothing to do.
        var foreign = await Assert.ThrowsAsync<RuleException>(() =>
            exports.AttemptAsync(context with { OrgId = other }, job, 1, default)
        );
        Assert.Equal("NOT_FOUND", foreign.Code);
        await database.RevokeAsync("export.run");
        Assert.Equal("FORBIDDEN", await RefusedAsync(context, Guid.CreateVersion7()));
        Assert.Equal("running", await StatusAsync(database, job));
        Assert.Equal("0", await database.OneAsync("SELECT count(*) FROM archive_file"));

        async Task<string> RefusedAsync(CommandContext who, Guid id) =>
            (await Assert.ThrowsAsync<RuleException>(() => exports.RequestAsync(who, id, default))).Code;
    }

    [Fact]
    public async Task An_export_that_keeps_failing_says_so_and_frees_the_next_one()
    {
        await using var database = await Database.CreateAsync();
        var context = await OwnerAsync(database);
        var exports = new ArchiveExports(new CommandRunner(database.Source, new NoJobs()), database.Source);
        var job = Guid.CreateVersion7();
        await exports.RequestAsync(context, job, default);
        // A table without an id cannot be put in order.
        await database.RunAsync("CREATE TABLE unordered (org_id uuid)");

        Assert.Equal("waiting", await exports.AttemptAsync(context, job, 1, default));
        Assert.Equal("waiting", await exports.AttemptAsync(context, job, 2, default));
        Assert.Equal("failed", await exports.AttemptAsync(context, job, 3, default));
        Assert.Equal("failed", await StatusAsync(database, job));
        await exports.RequestAsync(context, Guid.CreateVersion7(), default);
    }

    /// <summary>The golden shop has a cashier only. Give that member the archive grants explicitly.</summary>
    internal static async Task<CommandContext> OwnerAsync(Database database)
    {
        await database.GrantAsync("export.run");
        await database.GrantAsync("migration.run");
        return new CommandContext(Shop.Register.OrgId, "test") { ActorId = Golden.Id("cashierId") };
    }

    private static Task<string> StatusAsync(Database database, Guid job) =>
        database.OneAsync($"SELECT status FROM export_job WHERE id = '{job}'");
}
