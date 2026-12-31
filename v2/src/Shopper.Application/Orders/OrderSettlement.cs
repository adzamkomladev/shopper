using System.Text.Json;
using Shopper.Application.Ledger;
using Shopper.Application.Sales;
using Shopper.Application.Stock;
using Shopper.Domain;
using Shopper.Domain.Ledger;
using Shopper.Domain.Receipts;
using Shopper.Domain.Sales;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Orders;

/// <summary>As in v1, an order issues a web receipt from its original lines and uses the ordinary sale posting rules.</summary>
internal static class OrderSettlement
{
    internal static async Task PayAsync(
        CommandScope scope,
        Guid id,
        Guid payment,
        string method,
        string phone,
        long amount,
        CancellationToken ct
    )
    {
        var org = scope.OrgId;
        var now = IsoTime.Truncate(DateTimeOffset.UtcNow);
        var order = await scope.Db.FirstAsync(
            $"""
            SELECT o.status,o.hold_expires_at,o.store_id,o.branch_id,o.inbox_cursor,b.code,o.gross,s.mode,o.email,
              EXISTS(SELECT FROM stock_hold h WHERE h.org_id=o.org_id AND h.order_id=o.id AND h.released_at IS NULL AND h.expires_at>{now})
            FROM online_order o JOIN branch b ON b.org_id=o.org_id AND b.id=o.branch_id JOIN org s ON s.id=o.org_id
            WHERE o.org_id={org} AND o.id={id}
            """,
            r => new
            {
                Status = r.GetString(0),
                Deadline = r.Time(1),
                Store = r.GetGuid(2),
                Branch = r.GetGuid(3),
                Cursor = r.GetInt64(4),
                Code = r.Text(5),
                Gross = r.GetInt64(6),
                Mode = r.GetString(7),
                Email = r.Text(8),
                Held = r.GetBoolean(9),
            },
            ct
        ) ?? throw new RuleException("NOT_FOUND", "Order not found.");
        if (order.Status != "placed" || order.Deadline <= now || !order.Held)
        {
            var refund = Guid.CreateVersion7();
            var reason = order.Status is "placed" or "expired" or "cancelled" ? "late_payment" : "duplicate_payment";
            await scope.Db.ExecuteAsync(
                $"""
                INSERT INTO order_refund (id,org_id,order_payment_id,amount,reason)
                VALUES ({refund},{org},{payment},{amount},{reason})
                """,
                ct
            );
            scope.Stage(new OrderRefundDue(org, refund));
            return;
        }
        var lines = await scope.Db.QueryAsync(
            $"""
            SELECT id,product_id,price_id,payload->>'sku',payload->>'name',payload->>'baseUnit',payload->'tax'
            FROM online_order_line WHERE org_id={org} AND order_id={id} ORDER BY position
            """,
            r => new SaleLine(
                r.GetGuid(0),
                r.Maybe<Guid>(1) ?? Guid.Empty,
                r.Maybe<Guid>(2) ?? Guid.Empty,
                r.Text(3) ?? "",
                r.GetString(4),
                r.Text(5) ?? "each",
                JsonSerializer.Deserialize(r.GetString(6), DomainJson.Default.TaxSnapshot)!,
                0,
                null,
                null
            ),
            ct
        );
        var totals = SaleTotals.Of(lines.Select(l => l.Tax));
        if (totals.Gross != order.Gross || Money.RoundCash(totals.Gross, Money.Pesewa) != amount)
            throw new RuleException("TOTAL_CHANGED", "Payment does not match the stored order.");
        var number = $"{(string.IsNullOrEmpty(order.Code) ? "BR" : order.Code)}-W-{order.Cursor:D6}";
        var sale = new SaleSnapshot(
            id,
            id,
            org,
            Guid.Empty,
            order.Store,
            order.Branch,
            Guid.Empty,
            Guid.Empty,
            scope.Context.AppVersion,
            now,
            number,
            false,
            0,
            lines,
            totals,
            Money.Subtract(amount, totals.Gross),
            amount,
            0,
            amount,
            null,
            null,
            [new SaleTender(payment, method, amount, payment.ToString())]
        );
        var names = await DocumentRecords.NamesAsync(
            scope,
            order.Branch,
            Guid.Empty,
            Guid.Empty,
            new Dictionary<Guid, string> { { payment, phone } },
            ct
        );
        var receipt = ReceiptBuilder.Build(sale, names with { Device = "Online store", Cashier = "Online order" });
        var payload = JsonSerializer.SerializeToNode(receipt, DomainJson.Default.ReceiptDocument);
        await scope.Db.ExecuteAsync(
            $"""
            UPDATE online_order SET status='paid',paid_at={now},receipt_number={number},receipt={payload},updated_at=now()
            WHERE org_id={org} AND id={id}
            """,
            ct
        );
        var pdf = ReceiptPdf.Create(receipt);
        await scope.Db.ExecuteAsync(
            $"INSERT INTO order_receipt (org_id,order_id,pdf,sha256) VALUES ({org},{id},{pdf.Bytes},{pdf.Sha256})",
            ct
        );
        await scope.Db.ExecuteAsync(
            $"INSERT INTO online_order_event (org_id,order_id,status,at) VALUES ({org},{id},'paid',{now})",
            ct
        );
        if (order.Mode != "relay")
            await DocumentRecords.FiscalAsync(scope, receipt, order.Store, order.Branch, (null, null), ct, id);
        await scope.Db.ExecuteAsync(
            $"""
            INSERT INTO order_report_line (org_id,order_id,store_id,branch_id,source,kind,product_id,tender,tax,occurred_at)
            SELECT org_id,order_id,{order.Store},{order.Branch},'order','sale',product_id,{method},payload->'tax',{now}
            FROM online_order_line WHERE org_id={org} AND order_id={id}
            """,
            ct
        );
        await scope.Db.ExecuteAsync(
            $"""
            INSERT INTO stock_movement (org_id,order_id,branch_id,product_id,reason,quantity_thousandths,occurred_at)
            SELECT org_id,order_id,{order.Branch},product_id,'sale',-quantity_thousandths,{now}
            FROM online_order_line WHERE org_id={org} AND order_id={id} AND product_id IS NOT NULL
            """,
            ct
        );
        await StockHolds.ReleaseAsync(scope, id, "fulfilled", ct);
        var products = lines.Select(l => l.ProductId).Where(p => p != Guid.Empty).ToArray();
        await StockAlerts.RefreshAsync(scope, order.Branch, products, ct);
        var costs = await DocumentRecords.UnitCostsAsync(scope, order.Branch, products, ct);
        await Journal.PostAsync(
            scope,
            new JournalEntry("order", id, now, order.Branch, $"Online order {number}"),
            SalePostings.Of(sale, costs),
            ct
        );
        scope.Stage(new OrderTextDue(org, id, false));
        if (order.Email is not null)
            scope.Stage(new OrderConfirmed(org, id));
    }
}
