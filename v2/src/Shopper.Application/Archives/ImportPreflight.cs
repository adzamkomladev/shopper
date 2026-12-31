using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Npgsql;
using Shopper.Domain;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Archives;

/// <summary>Inspect uploaded bytes only. No path here applies rows, trusts a key or marks an import ready.</summary>
public sealed class ImportPreflight(CommandRunner commands, NpgsqlDataSource source)
{
    public static string Key(Guid import, Guid request) => $"preflight-{import}-{request}";

    public Task RequestAsync(CommandContext context, Guid import, Guid request, CancellationToken ct) =>
        commands.RunAsync(
            "migration.preflight.requested",
            context,
            async scope =>
            {
                await ArchiveFiles.RequireAsync(scope, "migration.run", ct);
                await ReadAsync(scope.Db, context.OrgId, import, ct);
                if (!await scope.ClaimAsync(Key(import, request), "archive-preflight", ct))
                    return new Outcome<bool>(false, null);
                scope.Stage(new ImportCheckRequested(scope.OrgId, import, request));
                return new Outcome<bool>(
                    true,
                    new AuditDetails(new JsonObject { ["requestId"] = request.ToString() })
                    {
                        Entity = "archive_import",
                        EntityId = import,
                    }
                );
            },
            ct
        );

    public async Task<JsonObject> CheckAsync(CommandContext context, Guid import, Guid request, CancellationToken ct)
    {
        var key = Key(import, request);
        await using var db = await source.OpenConnectionAsync(ct);
        var saved = await db.FirstAsync(
            $"SELECT output::text FROM workflow_step WHERE org_id={context.OrgId} AND instance_id={key} AND name='preflight'",
            r => r.GetString(0),
            ct
        );
        if (saved is not null)
            return JsonNode.Parse(saved)!.AsObject();
        var text = await ReadAsync(db, context.OrgId, import, ct);
        var outcome = await InspectAsync(db, context.OrgId, import, text, ct);
        return await commands.RunStepAsync(
            "migration.preflight",
            context,
            new Checkpoint(key, "archive-preflight", "preflight", "completed"),
            async scope =>
            {
                if (text != await ReadAsync(scope.Db, scope.OrgId, import, ct))
                    throw new RuleException("CONFLICT", "The manifest changed. Check the latest upload.");
                var audit = new JsonObject
                {
                    ["status"] = outcome["status"]!.ToString(),
                    ["reason"] = outcome["reason"]?.ToString(),
                };
                return new Outcome<JsonObject>(outcome, new AuditDetails(audit) { Entity = "archive_import", EntityId = import });
            },
            ct
        );
    }

    private static async Task<string> ReadAsync(NpgsqlConnection db, Guid org, Guid id, CancellationToken ct)
    {
        var found = await db.FirstAsync(
            $"SELECT status,manifest::text FROM archive_import WHERE org_id={org} AND id={id}",
            r => new { Status = r.GetString(0), Manifest = r.GetString(1) },
            ct
        ) ?? throw new RuleException("NOT_FOUND", "Import not found.");
        return found.Status == "uploading" ? found.Manifest : throw new RuleException("CONFLICT", "This upload is closed.");
    }

    private static async Task<JsonObject> InspectAsync(
        NpgsqlConnection db,
        Guid org,
        Guid import,
        string text,
        CancellationToken ct
    )
    {
        try
        {
            var manifest = JsonSerializer.Deserialize(text, ArchiveJson.Default.ArchiveManifest);
            if (manifest is null || manifest.ArchiveFormat < 1 || manifest.SchemaVersion < 0)
                return Refused("damaged_manifest");
            if (manifest.ArchiveFormat > 1)
                return Refused("newer_format");
            if (manifest.SchemaVersion > Migrator.LastV1Migrations)
                return Refused("newer_schema");
            if (manifest.Org.Id != org)
                return Refused("foreign_shop");
            var tables = (await ArchiveTable.ListAsync(db, ct)).Select(t => t.Name).Except(ArchiveInventory.Excluded).ToHashSet();
            var parts = new Dictionary<string, ArchivePart>();
            foreach (var (table, entry) in manifest.Tables)
            {
                if (!tables.Contains(table))
                    return Refused("unknown_table");
                if (
                    entry is null
                    || entry.Files.Any(f => f is null || f.Rows is null or < 0)
                    || entry.Files.Sum(f => (long)f.Rows!.Value) != entry.Rows
                )
                    return Refused("damaged_manifest");
                foreach (var file in entry.Files)
                    if (
                        !file.Path.StartsWith($"tables/{table}/", StringComparison.Ordinal)
                        || !file.Path.EndsWith(".ndjson", StringComparison.Ordinal)
                        || !parts.TryAdd(file.Path, file)
                    )
                        return Refused("damaged_manifest");
            }
            foreach (var file in manifest.Blobs)
                if (file is null || !file.Path.StartsWith("blobs/", StringComparison.Ordinal) || !parts.TryAdd(file.Path, file))
                    return Refused("damaged_manifest");
            var missing = new JsonArray();
            var changed = new JsonArray();
            foreach (var (name, part) in parts)
            {
                if (
                    name.Contains('\\')
                    || name.Split('/').Any(s => s is "" or "." or "..")
                    || part.Bytes < 0
                    || part.Sha256.Length != 64
                    || !part.Sha256.All(char.IsAsciiHexDigitLower)
                )
                    return Refused("damaged_manifest");
                var path = $"imports/{import}/{name}";
                var found = await db.FirstAsync(
                    $"""
                    SELECT sha256={part.Sha256} AND bytes={part.Bytes},
                      CASE WHEN {part.Rows is not null} AND bytes<=67108864 THEN content END
                    FROM archive_file WHERE org_id={org} AND key={path}
                    """,
                    r => new { Matches = r.GetBoolean(0), Bytes = r.IsDBNull(1) ? null : r.GetFieldValue<byte[]>(1) },
                    ct
                );
                if (found is null)
                    missing.Add((JsonNode?)JsonValue.Create(name));
                else if (!found.Matches)
                    changed.Add((JsonNode?)JsonValue.Create(name));
                else if (part.Rows is { } rows)
                {
                    if (found.Bytes is null)
                        return Refused("oversized_part");
                    var lines = Encoding.UTF8.GetString(found.Bytes).Split('\n', StringSplitOptions.RemoveEmptyEntries);
                    if (lines.Length != rows)
                        return Refused("damaged_manifest");
                    foreach (var line in lines)
                    {
                        using var row = JsonDocument.Parse(line);
                        if (
                            row.RootElement.ValueKind != JsonValueKind.Object
                            || !row.RootElement.TryGetProperty("org_id", out var tenant)
                            || tenant.ValueKind != JsonValueKind.String
                            || !tenant.TryGetGuid(out var owner)
                            || owner != org
                        )
                            return Refused("foreign_rows");
                    }
                }
            }
            return new JsonObject
            {
                ["status"] = missing.Count + changed.Count == 0 ? "signature_required" : "incomplete",
                ["missing"] = missing,
                ["changed"] = changed,
            };
        }
        catch (JsonException)
        {
            return Refused("damaged_manifest");
        }
    }

    private static JsonObject Refused(string reason) => new() { ["status"] = "refused", ["reason"] = reason };
}
