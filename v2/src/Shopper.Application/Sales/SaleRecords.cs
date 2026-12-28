using System.Text.Json;
using System.Text.Json.Nodes;
using Shopper.Application.Customers;
using Shopper.Application.Ledger;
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
        var receipt = ReceiptBuilder.Build(sale, await NamesAsync(scope, sale, payments, ct));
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
        await SaleAccounts.SpendAsync(scope, sale, at, ct);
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
        var fiscalDocId = await FiscalAsync(scope, sale, receipt, ct);
        var entry = new JournalEntry("sale", sale.Id, at, sale.BranchId, $"Sale {sale.ReceiptNumber ?? sale.LocalId.ToString()}");
        await Journal.PostAsync(scope, entry, SalePostings.Of(sale, await UnitCostsAsync(scope, sale, ct), earned), ct);
        // The day's report is folded again after this sale, and the shop's first sale ends its onboarding.
        await db.ExecuteAsync(
            $"""
            INSERT INTO store_day (org_id, store_id, day) VALUES ({scope.OrgId}, {sale.StoreId}, {Accra.Day(at)})
            ON CONFLICT (org_id, store_id, day) DO UPDATE SET rolled_at = NULL, updated_at = now()
            """,
            ct
        );
        await db.ExecuteAsync(
            $"""
            UPDATE onboarding SET first_sale_at = now(), status = 'trading', updated_at = now()
            WHERE org_id = {scope.OrgId} AND first_sale_at IS NULL
            """,
            ct
        );
        return fiscalDocId;
    }

    /// <summary>What the revenue authority will be told, kept with the sale. Nothing is submitted here.</summary>
    private static async Task<Guid?> FiscalAsync(
        CommandScope scope,
        SaleSnapshot sale,
        ReceiptDocument receipt,
        CancellationToken ct
    )
    {
        if (!receipt.Header.VatInvoice || receipt.Header.ReceiptNumber is null)
            return null;
        var id = Guid.CreateVersion7();
        await scope.Db.ExecuteAsync(
            $"""
            INSERT INTO fiscal_doc (id, org_id, store_id, branch_id, kind, sale_id, invoice_number, payload)
            VALUES ({id}, {scope.OrgId}, {sale.StoreId}, {sale.BranchId}, 'invoice', {sale.Id}, {receipt.Header.ReceiptNumber},
              {FiscalInvoice.Of(receipt)})
            """,
            ct
        );
        return id;
    }

    private static async Task<ReceiptNames> NamesAsync(
        CommandScope scope,
        SaleSnapshot sale,
        Dictionary<Guid, (Guid PaymentId, string Phone)> payments,
        CancellationToken ct
    ) =>
        (
            await scope.Db.FirstAsync(
                $"""
                SELECT o.name, o.tin, b.name, d.name, u.name FROM org o
                LEFT JOIN branch b ON b.org_id = o.id AND b.id = {sale.BranchId}
                LEFT JOIN device d ON d.org_id = o.id AND d.id = {sale.DeviceId}
                LEFT JOIN "user" u ON u.org_id = o.id AND u.id = {sale.CashierId}
                WHERE o.id = {scope.OrgId}
                """,
                r => new ReceiptNames(
                    r.GetString(0),
                    r.Text(1),
                    r.Text(2),
                    null,
                    r.Text(3),
                    r.Text(4),
                    null,
                    payments.ToDictionary(p => p.Key, p => p.Value.Phone)
                ),
                ct
            )
        )!;

    /// <summary>Each product's latest received cost at the branch; a product never received with a cost has none.</summary>
    private static async Task<Dictionary<Guid, long>> UnitCostsAsync(CommandScope scope, SaleSnapshot sale, CancellationToken ct)
    {
        var products = sale.Lines.Select(l => l.ProductId).Distinct().ToArray();
        var costs = await scope.Db.QueryAsync(
            $"""
            SELECT DISTINCT ON (product_id) product_id, unit_cost FROM stock_movement
            WHERE org_id = {scope.OrgId} AND branch_id = {sale.BranchId} AND product_id = ANY({products}) AND unit_cost IS NOT NULL
            ORDER BY product_id, occurred_at DESC, id DESC
            """,
            r => (Product: r.GetGuid(0), Cost: r.GetInt64(1)),
            ct
        );
        return costs.ToDictionary(c => c.Product, c => c.Cost);
    }
}
