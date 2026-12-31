using System.Text.Json;
using System.Text.Json.Nodes;
using Shopper.Domain.Receipts;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Fiscal;

/// <summary>Signing is a second issuance. Give web orders and browser registers the definitive invoice as part of settlement.</summary>
internal static class FiscalCopy
{
    internal static async Task IssueAsync(
        CommandScope scope,
        Guid? sale,
        Guid? order,
        Guid? refund,
        JsonNode mark,
        CancellationToken ct
    )
    {
        var original = await scope.Db.FirstAsync(
            $"""
            SELECT s.receipt::text FROM sale s JOIN browser_receipt b ON b.org_id=s.org_id AND b.sale_id=s.id
            WHERE s.org_id={scope.OrgId} AND s.id={sale}
            UNION ALL
            SELECT o.receipt::text FROM online_order o JOIN order_receipt b ON b.org_id=o.org_id AND b.order_id=o.id
            WHERE o.org_id={scope.OrgId} AND o.id={order}
            UNION ALL
            SELECT f.receipt::text FROM refund f JOIN credit_note_receipt b ON b.org_id=f.org_id AND b.refund_id=f.id
            WHERE f.org_id={scope.OrgId} AND f.id={refund}
            """,
            r => StoredReceipts.Read(r.GetString(0)),
            ct
        );
        if (original is null)
            return;
        using var signed = JsonDocument.Parse(mark.ToJsonString());
        var pdf = ReceiptPdf.Create(original with { Fiscal = signed.RootElement });
        if (refund is not null)
        {
            await scope.Db.ExecuteAsync(
                $"""
                UPDATE credit_note_receipt SET pdf={pdf.Bytes},sha256={pdf.Sha256}
                WHERE org_id={scope.OrgId} AND refund_id={refund}
                """,
                ct
            );
            return;
        }
        if (order is not null)
        {
            await scope.Db.ExecuteAsync(
                $"""
                UPDATE order_receipt SET pdf={pdf.Bytes},sha256={pdf.Sha256}
                WHERE org_id={scope.OrgId} AND order_id={order}
                """,
                ct
            );
            return;
        }
        await scope.Db.ExecuteAsync(
            $"""
            UPDATE browser_receipt SET pdf={pdf.Bytes},sha256={pdf.Sha256}
            WHERE org_id={scope.OrgId} AND sale_id={sale}
            """,
            ct
        );
    }
}
