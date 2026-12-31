using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Shopper.Application.Archives;
using Shopper.Domain;
using Shopper.Persistence.Commands;
using Shopper.Tests.Support;

namespace Shopper.Tests.Server;

/// <summary>An import is checked against the bytes that arrived, and its upload is left exactly as it was.</summary>
public sealed class ImportPreflightTests
{
    private const string Part = "tables/product/0001.ndjson";

    [Fact]
    public async Task Missing_files_are_named_and_a_complete_upload_still_needs_its_signature_checked()
    {
        await using var database = await Database.CreateAsync();
        var context = await ArchiveExportTests.OwnerAsync(database);
        var rows = Row(context.OrgId);
        var import = await OpenAsync(database, context.OrgId, Manifest(context.OrgId, rows));
        var untouched = await database.OneAsync("SELECT to_jsonb(i)::text FROM archive_import i");
        var (first, second) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        using var paystack = new FakePaystack();
        await using (var worker = await MomoWorker.StartAsync(database, paystack))
        {
            var imports = new ImportPreflight(worker.Commands, database.Source);
            await imports.RequestAsync(context, import, first, default);
            await imports.RequestAsync(context, import, first, default);
            await Until.TrueAsync(async () => await ChecksAsync(database) == "1");
        }
        // The upload's own list said the file had arrived; the check believes only the bytes.
        var missing = await ResultAsync(database, first);
        Assert.Equal("incomplete", missing["status"]!.GetValue<string>());
        Assert.Equal(Part, missing["missing"]![0]!.GetValue<string>());

        await ArriveAsync(database, context.OrgId, import, rows);
        await using (var restarted = await MomoWorker.StartAsync(database, paystack))
        {
            await restarted.StageAsync(new ImportCheckRequested(context.OrgId, import, first));
            await new ImportPreflight(restarted.Commands, database.Source).RequestAsync(context, import, second, default);
            await Until.TrueAsync(async () => await ChecksAsync(database) == "2");
            await Task.Delay(1_000);
        }

        Assert.Equal("2", await ChecksAsync(database));
        Assert.Equal("incomplete", (await ResultAsync(database, first))["status"]!.GetValue<string>());
        Assert.Equal("signature_required", (await ResultAsync(database, second))["status"]!.GetValue<string>());
        Assert.Equal(untouched, await database.OneAsync("SELECT to_jsonb(i)::text FROM archive_import i"));
        Assert.DoesNotContain(Part, await database.OneAsync("SELECT string_agg(payload::text, '') FROM audit_log"));
        // A subsequent import may use the same path and digest. Its files must arrive separately.
        var next = await CheckAsync(database, context, Manifest(context.OrgId, rows));
        Assert.Equal(Part, next["missing"]![0]!.GetValue<string>());
    }

    [Theory]
    [InlineData("newer_format", "$.archive_format", "2")]
    [InlineData("newer_schema", "$.schema_version", "9999")]
    [InlineData("damaged_manifest", "$.tables.product.rows", "5")]
    [InlineData("damaged_manifest", "$.tables.product.files[0].path", "\"tables/product/../sale.ndjson\"")]
    [InlineData("damaged_manifest", "$.tables.product.files[0].sha256", "\"nope\"")]
    [InlineData("damaged_manifest", "$.blobs", "null")]
    [InlineData("foreign_shop", "$.org.id", "\"01980000-0000-7000-8000-000000000001\"")]
    public async Task A_manifest_that_cannot_be_imported_is_refused_with_its_reason(string reason, string path, string value)
    {
        await using var database = await Database.CreateAsync();
        var context = await ArchiveExportTests.OwnerAsync(database);
        var manifest = Manifest(context.OrgId, Row(context.OrgId));
        Set(manifest, path, JsonNode.Parse(value));

        var result = await CheckAsync(database, context, manifest);

        Assert.Equal(("refused", reason), (result["status"]!.GetValue<string>(), result["reason"]!.GetValue<string>()));
    }

    [Fact]
    public async Task Changed_bytes_secret_tables_and_another_shop_s_rows_are_refused()
    {
        await using var database = await Database.CreateAsync();
        var context = await ArchiveExportTests.OwnerAsync(database);
        var foreign = Row(Guid.CreateVersion7());

        var changed = await CheckAsync(database, context, Manifest(context.OrgId, Row(context.OrgId)), foreign);
        var rows = await CheckAsync(database, context, Manifest(context.OrgId, foreign), foreign);
        var secret = Manifest(context.OrgId, foreign, "cashier_pin");
        var tables = await CheckAsync(database, context, secret);

        Assert.Equal(Part, changed["changed"]![0]!.GetValue<string>());
        Assert.Equal("foreign_rows", rows["reason"]!.GetValue<string>());
        Assert.Equal("unknown_table", tables["reason"]!.GetValue<string>());
    }

    [Fact]
    public async Task Another_shop_s_import_a_finished_one_and_an_unpermitted_person_are_refused()
    {
        await using var database = await Database.CreateAsync();
        var context = await ArchiveExportTests.OwnerAsync(database);
        var other = Guid.CreateVersion7();
        await database.RunAsync($"INSERT INTO org (id, name) VALUES ('{other}', 'Other shop')");
        var theirs = await OpenAsync(database, other, Manifest(other, Row(other)));
        var ours = await OpenAsync(database, context.OrgId, Manifest(context.OrgId, Row(context.OrgId)));
        await database.RunAsync($"UPDATE archive_import SET status = 'ready' WHERE id = '{ours}'");
        var imports = new ImportPreflight(new CommandRunner(database.Source, new NoJobs()), database.Source);

        Assert.Equal("NOT_FOUND", await RefusedAsync(theirs));
        Assert.Equal("CONFLICT", await RefusedAsync(ours));
        await database.RevokeAsync("migration.run");
        Assert.Equal("FORBIDDEN", await RefusedAsync(ours));
        Assert.Equal("0", await database.OneAsync("SELECT count(*) FROM workflow_run WHERE type = 'archive-preflight'"));

        async Task<string> RefusedAsync(Guid id) =>
            (
                await Assert.ThrowsAsync<RuleException>(() => imports.RequestAsync(context, id, Guid.CreateVersion7(), default))
            ).Code;
    }

    private static async Task<JsonObject> CheckAsync(
        Database database,
        CommandContext context,
        JsonObject manifest,
        string? content = null
    )
    {
        await database.RunAsync("DELETE FROM archive_import");
        var import = await OpenAsync(database, context.OrgId, manifest);
        if (content is not null)
            await ArriveAsync(database, context.OrgId, import, content);
        var imports = new ImportPreflight(new CommandRunner(database.Source, new NoJobs()), database.Source);
        return await imports.CheckAsync(context, import, Guid.CreateVersion7(), default);
    }

    private static string Row(Guid org) => $$"""{"id":"{{Guid.CreateVersion7()}}","org_id":"{{org}}"}""" + "\n";

    private static JsonObject Manifest(Guid org, string content, string table = "product")
    {
        var file =
            $$"""{"path":"{{Part.Replace("product", table)}}","bytes":{{content.Length}},"sha256":"{{Hash(content)}}","rows":1}""";
        return JsonNode
            .Parse(
                $$"""
                {"archive_format":1,"product_version":"1.0.0","schema_version":62,"created_at":"2026-07-01T00:00:00.000Z",
                 "public_key":"key","org":{"id":"{{org}}","name":"Shop","slug":"shop"},
                 "tables":{"{{table}}":{"rows":1,"files":[{{file}}]} },"blobs":[]}
                """
            )!
            .AsObject();
    }

    private static void Set(JsonObject manifest, string path, JsonNode? value)
    {
        var steps = path[2..].Replace("[0]", ".0").Split('.');
        JsonNode at = manifest;
        foreach (var step in steps[..^1])
            at = at is JsonArray list ? list[int.Parse(step)]! : at[step]!;
        at[steps[^1]] = value;
    }

    private static string Hash(string content) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(content)));

    private static async Task<Guid> OpenAsync(Database database, Guid org, JsonObject manifest)
    {
        var id = Guid.CreateVersion7();
        await database.RunAsync(
            $"""
            INSERT INTO archive_import (id, org_id, licence_id, manifest, signature, received)
            VALUES ('{id}', '{org}', '{Guid.CreateVersion7()}', '{manifest.ToJsonString()}', 'signature', '["{Part}"]')
            """
        );
        return id;
    }

    private static Task ArriveAsync(Database database, Guid org, Guid import, string content) =>
        database.RunAsync(
            $"INSERT INTO archive_file (org_id, key, content, sha256, bytes) VALUES ('{org}', 'imports/{import}/{Part}', convert_to('{content}', 'UTF8'), '{Hash(content)}', {content.Length})"
        );

    private static Task<string> ChecksAsync(Database database) =>
        database.OneAsync("SELECT count(*) FROM audit_log WHERE command = 'migration.preflight'");

    private static async Task<JsonNode> ResultAsync(Database database, Guid request) =>
        JsonNode.Parse(
            await database.OneAsync(
                $"SELECT output::text FROM workflow_step WHERE name = 'preflight' AND instance_id LIKE '%{request}'"
            )
        )!;
}
