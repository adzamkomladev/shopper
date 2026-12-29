using System.Text.Json;
using Shopper.Application.Ledger;
using Shopper.Application.Sales;
using Shopper.Application.Stock;
using Shopper.Domain;
using Shopper.Domain.Ledger;
using Shopper.Domain.Receipts;
using Shopper.Domain.Refunds;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Refunds;

/// <summary>Everything one accepted refund writes: the refund, its credit note, the goods back, the account and one entry.</summary>
internal static class RefundRecords
{
    /// <returns>The pending credit note, when the sale was a VAT invoice.</returns>
    public static async Task<Guid?> WriteAsync(
        CommandScope scope,
        RefundEvent recorded,
        SoldSale sold,
        RefundShare share,
        AccountMoves moves,
        string hash,
        DateTimeOffset at,
        CancellationToken ct
    )
    {
        var (db, refund) = (scope.Db, recorded.Refund);
        var names = await DocumentRecords.NamesAsync(scope, refund.BranchId, refund.DeviceId, refund.CashierId, null, ct);
        var receipt = ReceiptBuilder.Build(refund, sold.Sale.ReceiptNumber, sold.Sale.Customer, names);
        var payload = JsonSerializer.SerializeToNode(refund, DomainJson.Default.RefundSnapshot);
        var document = JsonSerializer.SerializeToNode(receipt, DomainJson.Default.ReceiptDocument);
        await db.ExecuteAsync(
            $"""
            INSERT INTO refund (id, org_id, device_id, store_id, branch_id, cashier_id, session_id, approver_id,
              original_sale_id, credit_note_number, reason, tender_kind, tender_reference, gross, cash_rounding, total,
              account_credit, points_returned, points_value, app_version, event_version, device_time, occurred_at, receipt,
              payload, content_hash)
            VALUES ({refund.Id}, {scope.OrgId}, {refund.DeviceId}, {refund.StoreId}, {refund.BranchId}, {refund.CashierId},
              {refund.SessionId}, {refund.ApproverId}, {refund.OriginalSaleId}, {refund.CreditNoteNumber}, {refund.Reason},
              {refund.Tender.Kind}, {refund.Tender.Reference}, {refund.Totals.Gross}, {refund.CashRounding}, {refund.Total},
              {share.Account}, {share.Points}, {share.PointsValue}, {refund.AppVersion}, {(long)recorded.V},
              {refund.DeviceTime}, {at}, {document}, {payload}, {hash})
            """,
            ct
        );
        var pdf = ReceiptPdf.Create(receipt);
        await db.ExecuteAsync(
            $"INSERT INTO credit_note_receipt(org_id,refund_id,pdf,sha256) VALUES({scope.OrgId},{refund.Id},{pdf.Bytes},{pdf.Sha256})",
            ct
        );
        var fiscalDocId = await DocumentRecords.FiscalAsync(
            scope,
            receipt,
            refund.StoreId,
            refund.BranchId,
            (null, refund.Id),
            ct
        );
        foreach (var line in refund.Lines)
        {
            var detail = JsonSerializer.SerializeToNode(line, DomainJson.Default.RefundLine);
            await db.ExecuteAsync(
                $"""
                INSERT INTO refund_line (id, org_id, refund_id, original_line_id, product_id, quantity_thousandths, payload)
                VALUES ({line.Id}, {scope.OrgId}, {refund.Id}, {line.OriginalLineId}, {line.ProductId},
                  {line.Tax.QuantityThousandths}, {detail})
                """,
                ct
            );
            await db.ExecuteAsync(
                $"""
                INSERT INTO stock_movement (org_id, branch_id, product_id, refund_id, refund_line_id, reason, quantity_thousandths, occurred_at)
                VALUES ({scope.OrgId}, {refund.BranchId}, {line.ProductId}, {refund.Id}, {line.Id}, 'return', {line.Tax.QuantityThousandths}, {at})
                """,
                ct
            );
        }
        await StockAlerts.RefreshAsync(scope, refund.BranchId, refund.Lines.Select(l => l.ProductId), ct);
        var takenBack = await RefundAccounts.SettleAsync(scope, refund, share, moves, at, ct);
        var costs = await DocumentRecords.UnitCostsAsync(scope, refund.BranchId, refund.Lines.Select(l => l.ProductId), ct);
        var memo = $"Refund {refund.CreditNoteNumber ?? refund.Id.ToString()}";
        await Journal.PostAsync(
            scope,
            new JournalEntry("refund", refund.Id, at, refund.BranchId, memo),
            AccountPostings.Of(refund, share, costs, takenBack),
            ct
        );
        await DocumentRecords.TouchDayAsync(scope, refund.StoreId, at, ct);
        return fiscalDocId;
    }
}
