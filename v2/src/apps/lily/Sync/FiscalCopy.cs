using System.Text.Json;
using Microsoft.Data.Sqlite;
using Shopper.Contracts;
using Shopper.Desktop.Registers;
using Shopper.Desktop.Storage;
using Shopper.Sync;

namespace Shopper.Desktop.Sync;

/// <summary>The feed, the signed paper and its pending PDF revision move together with the cursor.</summary>
internal static class FiscalCopy
{
    /// <summary>
    /// The marks of every paper still provisional here, for a snapshot that skips the feed rows carrying them. Any failure
    /// throws, so the snapshot is not applied and the next pass asks again.
    /// </summary>
    public static async Task<List<JsonElement>> SkippedAsync(
        RegisterFile register,
        LocalStore store,
        ShopClient client,
        CancellationToken ct
    )
    {
        var (sales, refunds) = await store.ReadAsync(db =>
            (Unsigned(db, register, new("local_sale")), Unsigned(db, register, new("refund")))
        );
        var marks = new List<JsonElement>();
        for (var from = 0; from < Math.Max(sales.Count, refunds.Count); from += SignaturesRequest.Most)
        {
            Guid[] Page(List<Guid> ids) => [.. ids.Skip(from).Take(SignaturesRequest.Most)];
            marks.AddRange((await client.SignaturesAsync(new(Page(sales), Page(refunds)), ct)).Signatures);
        }
        return marks;
    }

    private static List<Guid> Unsigned(SqliteConnection db, RegisterFile register, LocalName papers) =>
        db.Query(
            $"""
            SELECT id FROM {papers} WHERE org_id={register.OrgId} AND device_id={register.DeviceId}
              AND receipt IS NOT NULL AND coalesce(json_extract(receipt,'$.header.vatInvoice'),1)=1
              AND json_extract(receipt,'$.fiscal.signature') IS NULL
            ORDER BY id
            """,
            r => r.Id(0)
        );

    public static void Apply(SqliteConnection db, Guid org, JsonElement mark)
    {
        var signed = mark.GetRawText();
        if (mark.TryGetProperty("saleId", out var sale) && sale.ValueKind == JsonValueKind.String)
        {
            var id = sale.GetGuid();
            var issued = db.Execute(
                $"""
                UPDATE local_sale SET receipt=json_set(receipt,'$.fiscal',json({signed}))
                WHERE org_id={org} AND id={id} AND receipt IS NOT NULL AND json_extract(receipt,'$.fiscal.signature') IS NULL
                """
            );
            if (issued > 0)
                ReceiptUploads.Render(db, org, id);
        }
        if (mark.TryGetProperty("refundId", out var refund) && refund.ValueKind == JsonValueKind.String)
            db.Execute(
                $"""
                UPDATE refund SET receipt=json_set(receipt,'$.fiscal',json({signed}))
                WHERE org_id={org} AND id={refund.GetGuid()} AND json_extract(receipt,'$.fiscal.signature') IS NULL
                """
            );
    }
}
