using Shopper.Domain;
using Shopper.Domain.Receipts;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Sales;

/// <summary>What recording a sale and recording a refund have in common.</summary>
internal static class DocumentRecords
{
    /// <summary>What the revenue authority will be told, kept with its sale or refund. Submission waits for commit.</summary>
    /// <returns>The pending document, when the receipt is a VAT one.</returns>
    public static async Task<Guid?> FiscalAsync(
        CommandScope scope,
        ReceiptDocument receipt,
        Guid storeId,
        Guid branchId,
        (Guid? SaleId, Guid? RefundId) source,
        CancellationToken ct,
        Guid? orderId = null,
        Guid? orderRefundId = null,
        Guid? adjustmentId = null
    )
    {
        if (!receipt.Header.VatInvoice || receipt.Header.ReceiptNumber is null)
            return null;
        var id = Guid.CreateVersion7();
        var kind = receipt.Kind == "refund" ? "credit_note" : "invoice";
        await scope.Db.ExecuteAsync(
            $"""
            INSERT INTO fiscal_doc (id, org_id, store_id, branch_id, kind, sale_id, refund_id, order_id, order_refund_id,
              adjustment_credit_id, adjustment_invoice_id, invoice_number, payload)
            VALUES ({id}, {scope.OrgId}, {storeId}, {branchId}, {kind}, {source.SaleId}, {source.RefundId}, {orderId},
              {orderRefundId}, {(kind == "credit_note" ? adjustmentId : null)}, {(kind == "invoice" ? adjustmentId : null)},
              {receipt.Header.ReceiptNumber}, {FiscalInvoice.Of(receipt)})
            """,
            ct
        );
        scope.Stage(new FiscalQueued(scope.OrgId, storeId));
        return id;
    }

    public static async Task<ReceiptNames> NamesAsync(
        CommandScope scope,
        Guid branchId,
        Guid deviceId,
        Guid cashierId,
        IReadOnlyDictionary<Guid, string>? tenderPhones,
        CancellationToken ct
    ) =>
        (
            await scope.Db.FirstAsync(
                $"""
                SELECT o.name, o.tin, b.name, d.name, u.name FROM org o
                LEFT JOIN branch b ON b.org_id = o.id AND b.id = {branchId}
                LEFT JOIN device d ON d.org_id = o.id AND d.id = {deviceId}
                LEFT JOIN "user" u ON u.org_id = o.id AND u.id = {cashierId}
                WHERE o.id = {scope.OrgId}
                """,
                r => new ReceiptNames(r.GetString(0), r.Text(1), r.Text(2), null, r.Text(3), r.Text(4), null, tenderPhones),
                ct
            )
        )!;

    /// <summary>Each product's latest received cost at the branch; a product never received with a cost has none.</summary>
    public static async Task<Dictionary<Guid, long>> UnitCostsAsync(
        CommandScope scope,
        Guid branchId,
        IEnumerable<Guid> productIds,
        CancellationToken ct,
        DateTimeOffset? asOf = null
    )
    {
        var products = productIds.Distinct().ToArray();
        var costs = await scope.Db.QueryAsync(
            $"""
            SELECT DISTINCT ON (product_id) product_id, unit_cost FROM stock_movement
            WHERE org_id = {scope.OrgId} AND branch_id = {branchId} AND product_id = ANY({products}) AND unit_cost IS NOT NULL
              AND ({asOf}::timestamptz IS NULL OR occurred_at <= {asOf})
            ORDER BY product_id, occurred_at DESC, id DESC
            """,
            r => (Product: r.GetGuid(0), Cost: r.GetInt64(1)),
            ct
        );
        return costs.ToDictionary(c => c.Product, c => c.Cost);
    }

    /// <summary>Has the day's report folded again.</summary>
    public static Task TouchDayAsync(CommandScope scope, Guid storeId, DateTimeOffset at, CancellationToken ct) =>
        scope.Db.ExecuteAsync(
            $"""
            INSERT INTO store_day (org_id, store_id, day) VALUES ({scope.OrgId}, {storeId}, {Accra.Day(at)})
            ON CONFLICT (org_id, store_id, day) DO UPDATE SET rolled_at = NULL, updated_at = now()
            """,
            ct
        );
}
