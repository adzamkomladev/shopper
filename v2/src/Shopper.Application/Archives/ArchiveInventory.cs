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

    public static async Task<Inventory> BuildAsync(NpgsqlDataSource source, CommandContext context, CancellationToken ct) =>
        await ScanAsync(source, context, null, ct);

    internal static async Task<Inventory> ScanAsync(
        NpgsqlDataSource source,
        CommandContext context,
        ArchiveWriter? writer,
        CancellationToken ct
    )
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
            var files = new List<ArchivePart>();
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
                if (page.Count > 0)
                {
                    var bytes = Encoding.UTF8.GetBytes(string.Concat(page.Select(row => row.Line + "\n")));
                    hash.AppendData(bytes);
                    if (writer is not null)
                        files.Add(writer.Add($"tables/{table.Name}/{files.Count + 1:D4}.ndjson", bytes, page.Count));
                }
                count += page.Count;
                if (page.Count < 250)
                    break;
                last = page[^1].Id;
            }
            if (writer is not null)
                writer.Tables.Add(table.Name, new ArchiveRows(count, [.. files]));
            rows += count;
            tables[table.Name] = new JsonObject
            {
                ["rows"] = count,
                ["sha256"] = Convert.ToHexStringLower(hash.GetHashAndReset()),
            };
        }
        if (writer is not null)
        {
            await writer.FinishAsync(db, context, ct);
            return new Inventory("{}", rows, 0);
        }
        var documents = await DocumentsAsync(db, context.OrgId, ct);
        var missing = documents.Where(d => !d.Local).Select(d => d.Key).ToList();
        var output = new JsonObject
        {
            ["tables"] = tables,
            ["missing_blobs"] = new JsonArray([.. missing.Select(k => JsonValue.Create(k))]),
        };
        return new Inventory(output.ToJsonString(), rows, missing.Count);
    }

    internal sealed record Document(string Key, string Hash, long Length, string Path, bool Local);

    internal static Task<List<Document>> DocumentsAsync(NpgsqlConnection db, Guid org, CancellationToken ct) =>
        db.QueryAsync(
            $"""
            SELECT a.key,a.sha256,a.bytes,a.path,f.id IS NOT NULL FROM (
              SELECT key,sha256,size_bytes::bigint AS bytes,'blobs/'||key AS path FROM asset doc
              WHERE org_id={org} AND (purpose='product_image' OR (purpose='kyb_document'
                AND (key NOT LIKE 'receipts/kyb/%' OR verified_sha256 IS NOT NULL OR EXISTS(
                  SELECT FROM kyb_case k WHERE k.org_id=doc.org_id AND (
                    EXISTS(SELECT FROM jsonb_array_elements(k.documents) d WHERE d->>'assetId'=doc.id::text)
                    OR EXISTS(SELECT FROM jsonb_array_elements(k.directors) d WHERE d->>'cardAssetId'=doc.id::text)
                  )
                ))))
              UNION SELECT key,sha256,bytes::bigint,key FROM fiscal_archive WHERE org_id={org}
              UNION SELECT coalesce(a.receipt_object,a.key),a.verified_sha256,a.size_bytes::bigint,
                'blobs/'||coalesce(a.receipt_object,a.key) FROM asset a WHERE a.org_id={org}
                AND a.purpose='sale_receipt' AND a.verified_sha256 IS NOT NULL AND (
                  EXISTS(SELECT FROM sale s WHERE s.org_id=a.org_id AND s.receipt_asset_id=a.id)
                  OR EXISTS(SELECT FROM online_order o WHERE o.org_id=a.org_id AND o.receipt_asset_id=a.id))
            ) a LEFT JOIN archive_file f ON f.org_id={org} AND f.key=a.path AND f.sha256=a.sha256 AND f.bytes=a.bytes
            ORDER BY a.key
            """,
            r => new Document(r.GetString(0), r.GetString(1), r.GetInt64(2), r.GetString(3), r.GetBoolean(4)),
            ct
        );
}
