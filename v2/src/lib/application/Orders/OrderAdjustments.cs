using System.Text.Json.Nodes;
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

/// <summary>Apply a confirmed pick to stock, the original payer and the books in the ready command's transaction.</summary>
internal static class OrderAdjustments
{
    internal static async Task SettleAsync(CommandScope scope, Guid order, CancellationToken ct)
    {
        var org = scope.OrgId;
        var now = IsoTime.Truncate(DateTimeOffset.UtcNow);
        var original = await scope.Db.FirstAsync(
            $"""
            UPDATE online_order o SET fulfilled_gross=gross
            WHERE org_id={org} AND id={order} AND status='picking' AND channel='online'
              AND NOT EXISTS(SELECT FROM online_order_adjustment a WHERE a.org_id=o.org_id AND a.order_id=o.id)
            RETURNING store_id,branch_id,gross,receipt::text,paid_at,
              EXISTS(SELECT FROM online_order_pick p WHERE p.org_id=o.org_id AND p.order_id=o.id AND p.outcome<>'picked')
            """,
            r => new
            {
                Store = r.GetGuid(0),
                Branch = r.GetGuid(1),
                Gross = r.GetInt64(2),
                Receipt = r.Text(3),
                Paid = r.Maybe<DateTimeOffset>(4),
                Changed = r.GetBoolean(5),
            },
            ct
        ) ?? throw new RuleException("CONFLICT", "Refresh this order and check the picks.");
        if (!original.Changed)
            return;
        if (original.Receipt is null || original.Paid is null)
            throw new RuleException("CONFLICT", "Check the original payment and receipt before adjusting this order.");
        var goods = await OrderGoods.ReadAsync(scope.Db, org, order, ct);
        if (!goods.Sold.Any(i => i.ProductId is not null))
            throw new RuleException("EMPTY", "Nothing was picked. Cancel the order or change the picks.");
        if (goods.Credits.Length == 0)
            throw new RuleException("CONFLICT", "Review the picks and the original receipt before finishing.");
        var receipt = StoredReceipts.Read(original.Receipt);
        var payer = await OrderPayer.FindAsync(scope, order, original.Gross, ct);
        var credited = SaleTotals.Of(goods.Credits.Select(i => i.Tax));
        var charged = SaleTotals.Of(goods.Substitutes.Select(i => i.Tax));
        var difference = Money.Subtract(credited.Gross, charged.Gross);
        var after = Money.Subtract(original.Gross, difference);
        if (payer.Owed != 0 || after != Money.Sum(goods.Sold.Select(i => i.Tax.Gross)))
            throw new RuleException("CONFLICT", "Review the order and refund amounts before finishing.");
        // The provider transfers whole pesewas. Rounding the credit alone can leave a pesewa on the payment.
        var payable = Money.RoundCash(after, Money.Pesewa);
        if (payable == 0)
            throw new RuleException("EMPTY", "The picked goods round to zero. Cancel the order or change the picks.");
        await MoveAsync(scope, order, original.Branch, goods, now, ct);
        var due = Money.Subtract(payer.Amount, payable);
        Guid? refund = due == 0 ? null : await payer.RefundAsync(scope, "short_pick", due, ct);
        var adjustment = Guid.CreateVersion7();
        var number = receipt.Header.ReceiptNumber;
        await scope.Db.ExecuteAsync(
            $"""
            INSERT INTO online_order_adjustment(org_id,id,order_id,before_gross,after_gross,refund_amount,refund_id,credit_note_number,supplement_number)
            VALUES ({org},{adjustment},{order},{original.Gross},{after},{difference},{refund},{$"{number}-A"},
              {(goods.Substitutes.Length == 0 ? null : $"{number}-S")})
            """,
            ct
        );
        var docs = new OrderDocuments(order, original.Store, original.Branch, payer.Method, now, receipt);
        await docs.RecordAsync(scope, goods.Credits, "A", adjustment, true, ct);
        if (goods.Substitutes.Length != 0)
            await docs.RecordAsync(scope, goods.Substitutes, "S", adjustment, true, ct);
        await DocumentRecords.TouchDayAsync(scope, original.Store, now, ct);
        var returned = await CostAsync(scope, original.Branch, goods.Credits, original.Paid, ct);
        var replaced = await CostAsync(scope, original.Branch, goods.Substitutes, null, ct);
        await Journal.PostAsync(
            scope,
            new JournalEntry("order", adjustment, now, original.Branch, $"Picked online order {number}"),
            [
                new(Accounts.ForTender(payer.Method), -due),
                new(Accounts.Rounding, Money.Subtract(due, difference)),
                new(Accounts.Sales, Money.Subtract(difference, Money.Subtract(credited.Levies, charged.Levies))),
                new("vat", Money.Subtract(credited.Vat, charged.Vat)),
                new("nhil", Money.Subtract(credited.Nhil, charged.Nhil)),
                new("getfund", Money.Subtract(credited.Getfund, charged.Getfund)),
                new("covid", Money.Subtract(credited.Covid, charged.Covid)),
                new(Accounts.CostOfGoods, Money.Subtract(replaced, returned)),
                new(Accounts.Inventory, Money.Subtract(returned, replaced)),
            ],
            ct
        );
        await scope.Db.ExecuteAsync($"UPDATE online_order SET fulfilled_gross={after} WHERE org_id={org} AND id={order}", ct);
        var detail = new JsonObject
        {
            ["adjustmentId"] = adjustment.ToString(),
            ["refundId"] = refund?.ToString(),
            ["before"] = original.Gross,
            ["after"] = after,
            ["refundAmount"] = due,
        };
        await scope.AuditAsync("order.adjusted", new AuditDetails(detail) { Entity = "online_order", EntityId = order }, ct);
    }

    private static async Task MoveAsync(
        CommandScope scope,
        Guid order,
        Guid branch,
        OrderGoods goods,
        DateTimeOffset now,
        CancellationToken ct
    )
    {
        // Several lines can request the same replacement. Test the combined demand before returning missing goods.
        foreach (var group in goods.Substitutes.GroupBy(i => i.ProductId!.Value))
        {
            var available = await scope.Db.FirstAsync(
                $"SELECT stock_available({scope.OrgId},{branch},{group.Key},{now})",
                r => r.GetInt64(0),
                ct
            );
            if (available < group.Sum(i => i.Tax.QuantityThousandths))
                throw new RuleException("STOCK_SHORT", "There is not enough stock to make every substitution. Review the picks.");
        }
        foreach (var (items, returned) in new[] { (goods.Credits, true), (goods.Substitutes, false) })
        {
            foreach (var item in items)
                await scope.Db.ExecuteAsync(
                    $"""
                    INSERT INTO stock_movement(org_id,order_id,branch_id,product_id,reason,quantity_thousandths,occurred_at)
                    VALUES ({scope.OrgId},{order},{branch},{item.ProductId},{(returned ? "return" : "sale")},
                      {(returned ? item.Tax.QuantityThousandths : -item.Tax.QuantityThousandths)},{now})
                    """,
                    ct
                );
        }
        await StockAlerts.RefreshAsync(
            scope,
            branch,
            goods.Credits.Concat(goods.Substitutes).Select(i => i.ProductId!.Value),
            ct
        );
    }

    private static async Task<long> CostAsync(
        CommandScope scope,
        Guid branch,
        OrderItem[] items,
        DateTimeOffset? at,
        CancellationToken ct
    )
    {
        if (items.Length == 0)
            return 0;
        var costs = await DocumentRecords.UnitCostsAsync(scope, branch, items.Select(i => i.ProductId!.Value), ct, at);
        return Money.Sum(
            items.Select(i => Money.LineTotal(costs.GetValueOrDefault(i.ProductId!.Value), i.Tax.QuantityThousandths))
        );
    }
}
