using Shopper.Application.Registers;
using Shopper.Contracts;
using Shopper.Domain;
using Shopper.Persistence;

namespace Shopper.Application.Assets;

public sealed partial class ReceiptFiles
{
    private static string Replacement(Guid sale, string hash) => $"receipts/{sale}/{hash}.pdf";

    public Task<ReceiptGrant> IssueAsync(RegisterScope register, ReceiptFile file, string version, CancellationToken ct)
    {
        if (file.Size > Limit)
            throw new RuleException("FILE_TOO_LARGE", "Receipts must fit in 1 MiB.");
        if (file.Size < 1 || file.Sha256.Length != 64 || !file.Sha256.All(char.IsAsciiHexDigitLower))
            throw new RuleException("MALFORMED", "Supply the receipt size and SHA-256 digest.");
        return commands.RunAsync<ReceiptGrant>(
            "asset.receipt.issue",
            register.Context(version),
            async scope =>
            {
                var sale = file.SaleId;
                var org = scope.OrgId;
                var found = await scope.Db.FirstAsync(
                    $"""
                    SELECT s.receipt_asset_id, a.verified_sha256 FROM sale s
                    JOIN device d ON d.org_id=s.org_id AND d.id=s.device_id AND d.surface='desktop'
                    LEFT JOIN asset a ON a.org_id=s.org_id AND a.id=s.receipt_asset_id
                    WHERE s.org_id={org} AND s.id={sale} AND s.device_id={register.DeviceId}
                    """,
                    r => new { Asset = r.Maybe<Guid>(0), Hash = r.IsDBNull(1) ? null : r.GetString(1) },
                    ct
                ) ?? throw Missing();
                if (found.Asset is { } linked && found.Hash == file.Sha256)
                    return new(new(linked, sale, Linked: true), null);

                var path = found.Asset is null ? $"receipts/{sale}.pdf" : Replacement(sale, file.Sha256);
                var expires = DateTimeOffset.UtcNow.AddMinutes(5);
                var url = await store.SignAsync($"{org}/{path}", expires);
                var id = found.Asset is { } current
                    ? await scope.Db.FirstAsync(
                        $"""
                        UPDATE asset SET pending_sha256={file.Sha256},pending_size={file.Size},updated_at=now()
                        WHERE org_id={org} AND id={current} AND purpose='sale_receipt' RETURNING id
                        """,
                        r => r.GetGuid(0),
                        ct
                    )
                    : await scope.Db.FirstAsync(
                        $"""
                        INSERT INTO asset(org_id,purpose,visibility,bucket,key,file_name,content_type,size_bytes,sha256)
                        VALUES ({org},'sale_receipt','private','receipts',{path},{file.SaleId.ToString()
                            + ".pdf"},'application/pdf',{file.Size},{file.Sha256})
                        ON CONFLICT (org_id,key) DO UPDATE SET size_bytes=excluded.size_bytes,sha256=excluded.sha256,updated_at=now()
                        WHERE asset.purpose='sale_receipt' RETURNING id
                        """,
                        r => r.GetGuid(0),
                        ct
                    );
                if (id == Guid.Empty)
                    throw Missing();
                var grant = new ReceiptGrant(
                    id,
                    sale,
                    url,
                    "PUT",
                    new() { ["Content-Type"] = "application/pdf" },
                    expires.ToUnixTimeMilliseconds()
                );
                return new(grant, About(id, sale));
            },
            ct
        );
    }
}
