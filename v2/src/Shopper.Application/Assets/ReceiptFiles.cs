using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Npgsql;
using Shopper.Application.Registers;
using Shopper.Contracts;
using Shopper.Domain;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Assets;

public interface IReceiptObjects
{
    Task<string> SignAsync(string key, DateTimeOffset expires);
    Task<byte[]> ReadAsync(string key, int maximum, CancellationToken ct);
}

/// <summary>Only the till that sold the goods can supply its receipt. No bearer URL enters the audit log.</summary>
public sealed partial class ReceiptFiles(CommandRunner commands, NpgsqlDataSource source, IReceiptObjects store)
{
    public const int Limit = 1_048_576;

    public async Task<ReceiptLink> ConfirmAsync(RegisterScope register, Guid id, string version, CancellationToken ct)
    {
        // Reading a remote object must not stop checkout under the organization's command lock.
        var org = register.OrgId;
        await using var db = await source.OpenConnectionAsync(ct);
        var asset = await db.FirstAsync(
            $"""
            SELECT s.id,a.key,coalesce(a.pending_size,a.size_bytes),coalesce(a.pending_sha256,a.sha256),
              s.receipt_asset_id=a.id AND a.verified_sha256=a.sha256 AND a.pending_sha256 IS NULL,a.pending_sha256
            FROM asset a JOIN sale s ON s.org_id=a.org_id AND a.key='receipts/'||s.id::text||'.pdf'
            WHERE a.org_id={org} AND a.id={id} AND a.purpose='sale_receipt' AND s.device_id={register.DeviceId}
            """,
            r => new
            {
                Sale = r.GetGuid(0),
                Key = r.IsDBNull(5) ? r.GetString(1) : Replacement(r.GetGuid(0), r.GetString(5)),
                Size = r.GetInt32(2),
                Hash = r.GetString(3),
                Linked = !r.IsDBNull(4) && r.GetBoolean(4),
            },
            ct
        ) ?? throw Missing();
        var link = new ReceiptLink(id, asset.Sale);
        if (asset.Linked)
            return link;
        await db.CloseAsync();
        await VerifiedAsync($"{org}/{asset.Key}", asset.Size, asset.Hash, ct);
        return await commands.RunAsync<ReceiptLink>(
            "asset.receipt.confirm",
            register.Context(version),
            async scope =>
            {
                var changed = await scope.Db.ExecuteAsync(
                    $"""
                    UPDATE asset SET verified_sha256={asset.Hash},sha256={asset.Hash},size_bytes={asset.Size},
                      receipt_object={asset.Key},pending_sha256=NULL,pending_size=NULL,updated_at=now()
                    WHERE org_id={org} AND id={id} AND coalesce(pending_sha256,sha256)={asset.Hash}
                      AND coalesce(pending_size,size_bytes)={asset.Size} AND verified_sha256 IS DISTINCT FROM {asset.Hash}
                    """,
                    ct
                );
                var saved = await scope.Db.ExecuteAsync(
                    $"""
                    UPDATE sale SET receipt_asset_id={id},updated_at=now()
                    WHERE org_id={org} AND id={asset.Sale} AND receipt_asset_id IS NULL AND EXISTS (
                        SELECT FROM asset WHERE org_id={org} AND id={id} AND verified_sha256=sha256 AND sha256={asset.Hash})
                    """,
                    ct
                );
                if (changed + saved > 0)
                    return new(link, About(id, asset.Sale));
                if (
                    !await scope.Db.FirstAsync(
                        $"SELECT sha256={asset.Hash} AND verified_sha256=sha256 FROM asset WHERE org_id={org} AND id={id}",
                        r => !r.IsDBNull(0) && r.GetBoolean(0),
                        ct
                    )
                )
                    throw Changed();
                return new(link, null);
            },
            ct
        );
    }

    public async Task<byte[]?> ReadAsync(Guid org, Guid[] branches, Guid sale, CancellationToken ct)
    {
        await using var db = await source.OpenConnectionAsync(ct);
        var record = await db.FirstAsync(
            $"""
            SELECT b.pdf,coalesce(b.sha256,a.verified_sha256),a.size_bytes,coalesce(a.receipt_object,a.key) FROM sale s
            LEFT JOIN browser_receipt b ON b.org_id=s.org_id AND b.sale_id=s.id
            LEFT JOIN asset a ON a.org_id=s.org_id AND a.id=s.receipt_asset_id AND a.purpose='sale_receipt'
            WHERE s.org_id={org} AND s.id={sale} AND (cardinality({branches})=0 OR s.branch_id=ANY({branches}))
              AND (b.sale_id IS NOT NULL OR a.verified_sha256=a.sha256)
            """,
            r => new
            {
                Pdf = r.IsDBNull(0) ? null : r.GetFieldValue<byte[]>(0),
                Hash = r.GetString(1),
                Size = r.IsDBNull(2) ? 0 : r.GetInt32(2),
                Key = r.IsDBNull(3) ? null : r.GetString(3),
            },
            ct
        );
        if (record is null)
            return null;
        if (record.Pdf is { } pdf)
            return Hash(pdf) == record.Hash ? pdf : throw Changed();
        await db.CloseAsync();
        return await VerifiedAsync($"{org}/{record.Key}", record.Size, record.Hash, ct);
    }

    private async Task<byte[]> VerifiedAsync(string key, int size, string hash, CancellationToken ct)
    {
        if (size is < 1 or > Limit)
            throw Changed();
        var bytes = await store.ReadAsync(key, size, ct);
        return bytes.Length == size && Hash(bytes) == hash ? bytes : throw Changed();
    }

    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static RuleException Changed() => new("CONFLICT", "The receipt is missing or has changed.");

    private static RuleException Missing() => new("NOT_FOUND", "Receipt not found.");

    private static AuditDetails About(Guid id, Guid sale) =>
        new(new JsonObject { ["assetId"] = id.ToString(), ["saleId"] = sale.ToString() }) { Entity = "asset", EntityId = id };
}
