using System.Text.Json;
using Npgsql;
using Shopper.Domain.Receipts;
using Shopper.Persistence;

namespace Shopper.Apps.Aster.Pages;

/// <summary>Show the accepted mark on a reprint without rewriting the receipt that was issued at the till.</summary>
public sealed record ReceiptStamp(string Device, long Counter, string Signature, string? Image)
{
    internal static async Task<ReceiptStamp?> ReadAsync(
        NpgsqlConnection db,
        Guid org,
        Guid id,
        ReceiptDocument receipt,
        CancellationToken ct
    )
    {
        if (receipt.Fiscal is { ValueKind: JsonValueKind.Object } mark && mark.TryGetProperty("sdcId", out var device))
            return new ReceiptStamp(
                device.GetString()!,
                mark.GetProperty("counter").GetInt64(),
                mark.GetProperty("signature").GetString()!,
                FiscalCode.Image(mark.TryGetProperty("qr", out var qr) ? qr.GetString() : null)
            );
        var refund = receipt.Kind == "refund";
        return await db.FirstAsync(
            $"""
            SELECT sdc_id,sdc_counter,signature,qr FROM fiscal_doc
            WHERE org_id={org} AND status='accepted' AND sdc_id IS NOT NULL AND sdc_counter IS NOT NULL AND signature IS NOT NULL
              AND (({refund} AND refund_id={id}) OR (NOT {refund} AND sale_id={id}))
            """,
            r => new ReceiptStamp(r.GetString(0), r.GetInt64(1), r.GetString(2), FiscalCode.Image(r.Text(3))),
            ct
        );
    }
}
