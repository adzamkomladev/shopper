using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Shopper.Desktop.Registers;
using Shopper.Desktop.Storage;
using Shopper.Domain.Receipts;
using Shopper.Sync;

namespace Shopper.Desktop.Sync;

/// <summary>The original bytes stay on the till. A storage outage must not hold sales, refunds or change replay up.</summary>
internal sealed class ReceiptUploads(RegisterFile register, ShopClient client, LocalStore store, LocalCommands commands)
{
    private long _offUntil;

    public async Task RunAsync(CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (now < _offUntil)
            return;
        var due = await store.ReadAsync(db =>
            db.Query(
                $"""
                SELECT o.sale_id FROM receipt_output o JOIN local_sale s ON s.id=o.sale_id AND s.org_id=o.org_id
                WHERE o.org_id={register.OrgId} AND s.device_id={register.DeviceId} AND s.store_sequence IS NOT NULL
                  AND (o.uploaded_at IS NULL OR o.pdf_stale=1) AND coalesce(o.next_upload_at,0)<={now}
                ORDER BY o.sale_id LIMIT 12
                """,
                r => r.Id(0)
            )
        );
        foreach (var id in due)
        {
            var pdf = await StoredAsync(id);
            if (pdf is null)
                continue;
            try
            {
                var asset = await client.StoreReceiptAsync(new(id, pdf.Bytes.Length, pdf.Sha256), pdf.Bytes, ct);
                await commands.RunAsync("receipt.upload", new LocalActor(), db =>
                {
                    db.Execute(
                        $"""
                        UPDATE receipt_output SET uploaded_at={DateTimeOffset.UtcNow},asset_id={asset},upload_attempts=0,next_upload_at=NULL
                        WHERE org_id={register.OrgId} AND sale_id={id} AND pdf_sha256={pdf.Sha256} AND pdf_stale=0
                        """
                    );
                    return (0, new LocalAudit(new JsonObject { ["assetId"] = asset.ToString() }, "sale", id));
                });
            }
            catch (Exception error)
                when (!ct.IsCancellationRequested
                    && error is ServerUnreachable or ServerRefused or HttpRequestException or OperationCanceledException
                )
            {
                var off = error is ServerRefused { Code: "STORAGE_OFF" };
                var retryAt = await commands.RunAsync("receipt.upload.failed", new LocalActor(), db =>
                {
                    // Storage that is off fails whichever receipt is tried, so the most attempts so far count for them all.
                    var attempts = db.First(
                        $"""
                        SELECT max(upload_attempts) FROM receipt_output
                        WHERE org_id={register.OrgId} AND (sale_id={id} OR ({off} AND (uploaded_at IS NULL OR pdf_stale=1)))
                        """,
                        r => r.GetInt64(0)
                    );
                    var wait = TimeSpan.FromSeconds(Math.Min(3600, 60 << (int)Math.Min(attempts, 6)));
                    var next = (DateTimeOffset.UtcNow + wait).ToUnixTimeMilliseconds();
                    db.Execute(
                        $"""
                        UPDATE receipt_output SET upload_attempts={attempts + 1},next_upload_at={next}
                        WHERE org_id={register.OrgId} AND sale_id={id}
                        """
                    );
                    return (
                        next,
                        new LocalAudit(
                            new JsonObject { ["reason"] = error is ServerRefused refused ? refused.Code : "unavailable" },
                            "sale",
                            id
                        )
                    );
                });
                if (off)
                    _offUntil = retryAt;
                if (off || error is not ServerRefused)
                    break;
            }
        }
    }

    private async Task<ReceiptPdf?> StoredAsync(Guid id)
    {
        var file = await store.ReadAsync(db =>
            db.First(
                $"SELECT pdf,pdf_sha256 FROM receipt_output WHERE org_id={register.OrgId} AND sale_id={id} AND pdf IS NOT NULL AND pdf_stale=0",
                r => new ReceiptPdf((byte[])r[0], r.GetString(1))
            )
        );
        if (file is not null)
            return file;
        // A v1 shutdown can leave a receipt ready for its first PDF or waiting for the fiscal copy.
        return await commands.RunAsync("receipt.render", new LocalActor(), db =>
        {
            var pdf = Render(db, register.OrgId, id);
            return (pdf, new LocalAudit(new JsonObject { ["size"] = pdf.Bytes.Length }, "sale", id));
        });
    }

    internal static ReceiptPdf Render(SqliteConnection db, Guid org, Guid id)
    {
        var document = db.First($"SELECT receipt FROM local_sale WHERE org_id={org} AND id={id}", r => r.GetString(0));
        var pdf = ReceiptPdf.Create(StoredReceipts.Read(document!));
        db.Execute(
            $"""
            UPDATE receipt_output SET pdf={pdf.Bytes},pdf_size={pdf.Bytes.Length},pdf_sha256={pdf.Sha256},pdf_stale=0,uploaded_at=NULL,next_upload_at=NULL
            WHERE org_id={org} AND sale_id={id}
            """
        );
        return pdf;
    }
}
