using System.Text.Json;
using System.Text.Json.Nodes;
using Shopper.Application.Catalogue;
using Shopper.Application.Customers;
using Shopper.Application.Ledger;
using Shopper.Application.Stock;
using Shopper.Application.Verification;
using Shopper.Domain;
using Shopper.Domain.Ledger;
using Shopper.Domain.Receipts;
using Shopper.Domain.Sales;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Sales;

/// <summary>Everything one accepted sale writes: the sale, its fiscal document, stock, and one balanced journal entry.</summary>
internal static class SaleRecords
{
    /// <returns>The pending fiscal document, when the sale is a VAT invoice.</returns>
    public static async Task<Guid?> WriteAsync(
        CommandScope scope,
        SaleEvent recorded,
        Guid? customerId,
        string hash,
        DateTimeOffset at,
        Dictionary<Guid, (Guid PaymentId, string Phone)> payments,
        CancellationToken ct
    )
    {
        var (db, sale) = (scope.Db, recorded.Sale);
        var names = await DocumentRecords.NamesAsync(
            scope,
            sale.BranchId,
            sale.DeviceId,
            sale.CashierId,
            payments.ToDictionary(p => p.Key, p => p.Value.Phone),
            ct
        );
        var tin = await ReferenceHistory.SellerTinAsync(scope, at, names.Tin, ct);
        var receipt = ReceiptBuilder.Build(sale, names with { Tin = tin });
        var payload = JsonSerializer.SerializeToNode(sale, DomainJson.Default.SaleSnapshot);
        var document = JsonSerializer.SerializeToNode(receipt, DomainJson.Default.ReceiptDocument);
        await db.ExecuteAsync(
            $"""
            INSERT INTO sale (id, org_id, device_id, local_id, store_id, branch_id, cashier_id, session_id, app_version,
              event_version, device_time, occurred_at, receipt_number, receipt, total, cash_rounding, paid, change, payload,
              content_hash, customer_id)
            VALUES ({sale.Id}, {scope.OrgId}, {sale.DeviceId}, {sale.LocalId}, {sale.StoreId}, {sale.BranchId},
              {sale.CashierId}, {sale.SessionId}, {sale.AppVersion}, {(long)recorded.V}, {sale.DeviceTime}, {at},
              {sale.ReceiptNumber}, {document}, {sale.Total}, {sale.CashRounding}, {sale.Paid}, {sale.Change}, {payload}, {hash},
              {customerId})
            """,
            ct
        );
        if (
            await db.FirstAsync(
                $"SELECT surface = 'browser' FROM device WHERE org_id = {scope.OrgId} AND id = {sale.DeviceId}",
                r => r.GetBoolean(0),
                ct
            )
        )
        {
            var pdf = ReceiptPdf.Create(receipt);
            await db.ExecuteAsync(
                $"INSERT INTO browser_receipt (org_id, sale_id, pdf, sha256) VALUES ({scope.OrgId}, {sale.Id}, {pdf.Bytes}, {pdf.Sha256})",
                ct
            );
        }
        foreach (var line in sale.Lines)
        {
            var detail = JsonSerializer.SerializeToNode(line, DomainJson.Default.SaleLine);
            await db.ExecuteAsync(
                $"""
                INSERT INTO sale_line (id, org_id, sale_id, product_id, price_id, tax_rule_id, payload)
                VALUES ({line.Id}, {scope.OrgId}, {sale.Id}, {line.ProductId}, {line.PriceId}, {line.Tax.Rule.Id}, {detail})
                """,
                ct
            );
            await db.ExecuteAsync(
                $"""
                INSERT INTO stock_movement (org_id, branch_id, product_id, sale_id, sale_line_id, reason, quantity_thousandths, occurred_at)
                VALUES ({scope.OrgId}, {sale.BranchId}, {line.ProductId}, {sale.Id}, {line.Id}, 'sale', {-line.Tax.QuantityThousandths}, {at})
                """,
                ct
            );
        }
        await StockAlerts.RefreshAsync(scope, sale.BranchId, sale.Lines.Select(l => l.ProductId), ct);
        await SaleAccounts.SpendAsync(scope, sale, customerId, at, ct);
        foreach (var (position, tender) in sale.Tenders.Index())
        {
            Guid? paymentId = payments.TryGetValue(tender.Id, out var payment) ? payment.PaymentId : null;
            Guid? holdId = tender.Kind is TenderKinds.Credit or TenderKinds.Loyalty ? tender.Id : null;
            await db.ExecuteAsync(
                $"""
                INSERT INTO sale_tender (id, org_id, sale_id, position, kind, amount, reference, approval_code, last4, network, payment_id, hold_id)
                VALUES ({tender.Id}, {scope.OrgId}, {sale.Id}, {position}, {tender.Kind}, {tender.Amount}, {tender.Reference},
                  {tender.ApprovalCode}, {tender.Last4}, {tender.Network}, {paymentId}, {holdId})
                """,
                ct
            );
        }
        var earned = await SaleAccounts.EarnAsync(scope, sale, customerId, at, ct);
        var fiscalDocId = await DocumentRecords.FiscalAsync(scope, receipt, sale.StoreId, sale.BranchId, (sale.Id, null), ct);
        var costs = await DocumentRecords.UnitCostsAsync(scope, sale.BranchId, sale.Lines.Select(l => l.ProductId), ct);
        var entry = new JournalEntry("sale", sale.Id, at, sale.BranchId, $"Sale {sale.ReceiptNumber ?? sale.LocalId.ToString()}");
        await Journal.PostAsync(scope, entry, SalePostings.Of(sale, costs, earned), ct);
        await TradingFlow.SaleAsync(scope, ct);
        await DocumentRecords.TouchDayAsync(scope, sale.StoreId, at, ct);
        // The shop's first sale ends its onboarding.
        await db.ExecuteAsync(
            $"""
            UPDATE onboarding SET first_sale_at = now(), status = 'trading', updated_at = now()
            WHERE org_id = {scope.OrgId} AND first_sale_at IS NULL
            """,
            ct
        );
        return fiscalDocId;
    }
}
