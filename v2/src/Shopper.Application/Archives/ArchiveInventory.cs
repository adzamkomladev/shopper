using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Npgsql;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Archives;

public sealed record Inventory(string Json, long Rows, int Missing);

/// <summary>Measure a consistent snapshot in v1's table order and NDJSON encoding. Never copy sign-in secrets.</summary>
public static class ArchiveInventory
{
    public static readonly string[] Excluded =
    [
        "licence_revocation",
        "licence_purchase",
        "session",
        "verification",
        "session_key",
        "cashier_pin",
        "device_credential",
        "device_enrollment",
        "enrollment_attempt",
        "shop_login",
        "shop_session",
        "shopper_meta",
        "archive_key",
        "export_job",
        "archive_import",
        "cloud_move",
        "box_move",
        "relay_box",
        "relay_nonce",
        "relay_published",
        "online_availability",
        "archive_file",
    ];

    public static readonly IReadOnlyDictionary<string, string[]> Hidden = new Dictionary<string, string[]>
    {
        ["account"] = ["password", "access_token", "refresh_token", "id_token"],
        ["invitation"] = ["token_digest"],
        ["online_order"] = ["view_token_digest"],
        ["registration_request"] = ["verification_digest"],
        ["kyc_case"] = ["otp_digest"],
        ["cashier_session"] = ["token_hash"],
    };

    public static async Task<Inventory> BuildAsync(NpgsqlDataSource source, CommandContext context, CancellationToken ct)
    {
        await using var db = await source.OpenConnectionAsync(ct);
        await using var transaction = await db.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        await db.ExecuteAsync($"SET TRANSACTION READ ONLY", ct);
        var tables = new JsonObject();
        long rows = 0;
        foreach (var table in (await ArchiveTable.ListAsync(db, ct)).Where(t => !Excluded.Contains(t.Name)))
        {
            var hidden = Hidden.GetValueOrDefault(table.Name, []);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            Guid? last = null;
            long count = 0;
            while (true)
            {
                var page = await db.QueryAsync(
                    $"""
                    SELECT id,(to_jsonb(t)-{hidden}::text[])::text FROM {table} t WHERE org_id={context.OrgId}
                    AND ({last}::uuid IS NULL OR id>{last}::uuid) ORDER BY id LIMIT 250
                    """,
                    r => (Id: r.GetGuid(0), Line: r.GetString(1)),
                    ct
                );
                foreach (var row in page)
                    hash.AppendData(Encoding.UTF8.GetBytes(row.Line + "\n"));
                count += page.Count;
                if (page.Count < 250)
                    break;
                last = page[^1].Id;
            }
            rows += count;
            tables[table.Name] = new JsonObject
            {
                ["rows"] = count,
                ["sha256"] = Convert.ToHexStringLower(hash.GetHashAndReset()),
            };
        }
        var missing = await db.QueryAsync(
            $"""
            SELECT a.key FROM (
              SELECT key,'blobs/'||key AS path,sha256,size_bytes AS bytes FROM asset
              WHERE org_id={context.OrgId} AND purpose IN ('product_image','kyb_document')
              UNION SELECT key,key,sha256,bytes FROM fiscal_archive WHERE org_id={context.OrgId}
            ) a WHERE NOT EXISTS (SELECT FROM archive_file f WHERE f.org_id={context.OrgId} AND f.key=a.path
              AND f.sha256=a.sha256 AND f.bytes=a.bytes) ORDER BY a.key
            """,
            r => r.GetString(0),
            ct
        );
        var output = new JsonObject
        {
            ["tables"] = tables,
            ["missing_blobs"] = new JsonArray([.. missing.Select(k => JsonValue.Create(k))]),
        };
        return new Inventory(output.ToJsonString(), rows, missing.Count);
    }
}
