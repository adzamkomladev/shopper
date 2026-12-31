using System.Text.Json.Nodes;
using Shopper.Application.Ledger;
using Shopper.Application.Sales;
using Shopper.Application.Stock;
using Shopper.Domain;
using Shopper.Domain.Ledger;
using Shopper.Domain.Receipts;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Orders;

/// <summary>Close a local order under the management command lock. A separate worker returns the payment.</summary>
internal static class OrderCompensation
{
    internal static async Task RefundAsync(CommandScope scope, Guid id, string reason, CancellationToken ct)
    {
        var org = scope.OrgId;
        var now = IsoTime.Truncate(DateTimeOffset.UtcNow);
        var order = await scope.Db.FirstAsync(
            $"""
            UPDATE online_order o SET status='refunded', updated_at={now}
            WHERE org_id={org} AND id={id} AND channel='online' AND receipt IS NOT NULL
              AND CASE WHEN {reason}='declined' THEN status='paid'
                    ELSE status IN ('accepted','picking','ready','out_for_delivery') END
            RETURNING store_id,branch_id,gross,receipt::text,
              EXISTS(SELECT FROM fiscal_doc f WHERE f.org_id=o.org_id AND f.order_id=o.id),
              (SELECT a.id FROM online_order_adjustment a WHERE a.org_id=o.org_id AND a.order_id=o.id),
              coalesce(fulfilled_gross,gross)
            """,
            r => new
            {
                Store = r.GetGuid(0),
                Branch = r.GetGuid(1),
                Gross = r.GetInt64(2),
                Receipt = StoredReceipts.Read(r.GetString(3)),
                Fiscal = r.GetBoolean(4),
                Adjustment = r.Maybe<Guid>(5),
                Final = r.GetInt64(6),
            },
            ct
        ) ?? throw new RuleException("CONFLICT", "Refresh this order and check its original receipt.");

        // A pick still being edited has no financial effect. Only a settled adjustment reduces the balance.
        var goods = await OrderGoods.ReadAsync(scope.Db, org, id, ct, includePicks: order.Adjustment is not null);
        var payment = await OrderPayer.FindAsync(scope, id, order.Gross, ct);
        var amount = Money.Subtract(payment.Amount, payment.Owed);
        if (Money.Sum(goods.Sold.Select(i => i.Tax.Gross)) != order.Final || Money.RoundCash(order.Final, Money.Pesewa) != amount)
            throw new RuleException("CONFLICT", "Check the picked goods and earlier refunds before cancelling.");
        var refund = await payment.RefundAsync(scope, reason, amount, ct);
        await scope.Db.ExecuteAsync(
            $"""
            INSERT INTO online_order_event(org_id,order_id,status,actor_id,at)
            VALUES ({org},{id},'refunded',{scope.Context.ActorId},{now})
            """,
            ct
        );
        await ReverseAsync(scope, id, refund, order.Branch, order.Adjustment, order.Receipt.Header.ReceiptNumber, now, ct);

        var products = await scope.Db.QueryAsync(
            $"""
            INSERT INTO stock_movement(org_id,order_id,branch_id,product_id,reason,quantity_thousandths,occurred_at)
            SELECT org_id,order_id,branch_id,product_id,'return',-sum(quantity_thousandths),{now}
            FROM stock_movement WHERE org_id={org} AND order_id={id} AND branch_id={order.Branch}
            GROUP BY org_id,order_id,branch_id,product_id HAVING sum(quantity_thousandths)<0
            RETURNING product_id
            """,
            r => r.GetGuid(0),
            ct
        );
        await StockAlerts.RefreshAsync(scope, order.Branch, products, ct);
        var docs = new OrderDocuments(id, order.Store, order.Branch, payment.Method, now, order.Receipt);
        await docs.RecordAsync(scope, goods.Sold, "C", refund, order.Fiscal, ct);
        await DocumentRecords.TouchDayAsync(scope, order.Store, now, ct);
        scope.Stage(new OrderTextDue(org, id, false, "refunded"));
        var payload = new JsonObject
        {
            ["id"] = id.ToString(),
            ["reason"] = reason,
            ["refundId"] = refund.ToString(),
            ["paymentId"] = payment.Id.ToString(),
            ["amount"] = amount,
        };
        await scope.AuditAsync("order.refund", new AuditDetails(payload) { Entity = "online_order", EntityId = id }, ct);
    }

    private static async Task ReverseAsync(
        CommandScope scope,
        Guid order,
        Guid refund,
        Guid branch,
        Guid? adjustment,
        string? number,
        DateTimeOffset now,
        CancellationToken ct
    )
    {
        // Use the entry as posted, including the cost at payment time, even if a later delivery has changed that cost.
        var lines = await scope.Db.QueryAsync(
            $"""
            SELECT original.id,a.system_key,l.amount FROM journal_entry original
            JOIN journal_entry e ON e.org_id=original.org_id AND e.branch_id=original.branch_id AND e.source='order'
              AND e.source_id IN (original.source_id, {adjustment})
            JOIN journal_line l ON l.org_id=e.org_id AND l.entry_id=e.id
            JOIN ledger_account a ON a.org_id=l.org_id AND a.id=l.account_id
            WHERE original.org_id={scope.OrgId} AND original.source='order' AND original.source_id={order} AND original.branch_id={branch}
            """,
            r => (Entry: r.GetGuid(0), Account: r.Text(1), Amount: r.GetInt64(2)),
            ct
        );
        if (lines.Count == 0 || lines.Any(l => l.Account is null))
            throw new RuleException("CONFLICT", "Check the original journal entry before refunding this order.");
        await Journal.PostAsync(
            scope,
            new JournalEntry("reversal", refund, now, branch, $"Refund of online order {number}", lines[0].Entry),
            [.. lines.Select(l => new Posting(l.Account!, Money.Subtract(0, l.Amount)))],
            ct
        );
    }
}
