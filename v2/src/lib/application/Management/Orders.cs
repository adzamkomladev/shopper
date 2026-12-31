using Shopper.Application.Orders;
using Shopper.Contracts;
using Shopper.Domain;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Management;

internal sealed partial record Desk
{
    private async Task<Section> OrdersAsync(CancellationToken ct)
    {
        var rows = await Db.QueryAsync(
            $"""
            SELECT o.id,o.inbox_cursor,o.status,o.fulfilment,o.slot_start,b.name,o.customer_name,coalesce(o.fulfilled_gross,o.gross),o.xmin::text,
              goods.summary,
              o.channel, o.customer_phone,concat_ws(', ',o.delivery_address->>'line1',o.delivery_address->>'area',
                o.delivery_address->>'city',o.delivery_address->>'landmark'),
              EXISTS(SELECT FROM workflow_run w WHERE w.org_id=o.org_id AND w.instance_id=o.id::text
                AND w.type='online-order' AND w.engine IS NULL AND w.status IN ('waiting','running','compensating')),
              goods.items,
              (SELECT f.status FROM order_refund f JOIN order_payment p ON p.org_id=f.org_id AND p.id=f.order_payment_id
               WHERE p.org_id=o.org_id AND p.order_id=o.id AND f.reason NOT IN ('late_payment','duplicate_payment')
               ORDER BY f.status='processed', f.created_at DESC LIMIT 1),goods.labels
            FROM online_order o JOIN branch b ON b.org_id=o.org_id AND b.id=o.branch_id
            CROSS JOIN LATERAL (
              SELECT string_agg(label,', ' ORDER BY position) AS summary,
                array_agg(id ORDER BY position) FILTER (WHERE product_id IS NOT NULL) AS items,
                array_agg(label ORDER BY position) FILTER (WHERE product_id IS NOT NULL) AS labels
              FROM (
                SELECT l.id,l.position,l.product_id,
                  coalesce(l.payload->>'name',item.name,l.payload->>'sku','Item '||l.position)
                  ||' × '||trim_scale(l.quantity_thousandths::numeric/1000)||' '||coalesce(l.payload->>'baseUnit',item.base_unit,'each')
                  ||CASE WHEN p.outcome IN ('short','substituted') THEN ' (picked '||trim_scale(p.picked_thousandths::numeric/1000)||
                    coalesce(' + '||(p.substitute_payload->>'name')||' × '||trim_scale(p.substitute_quantity_thousandths::numeric/1000),'')||')'
                    ELSE '' END AS label
                FROM online_order_line l LEFT JOIN online_order_pick p ON p.org_id=l.org_id AND p.order_id=l.order_id AND p.line_id=l.id
                LEFT JOIN product item ON item.org_id=l.org_id AND item.id=l.product_id
                WHERE l.org_id=o.org_id AND l.order_id=o.id
              ) lines
            ) goods
            WHERE o.org_id={Org} AND (cardinality({Branches})=0 OR o.branch_id=ANY({Branches}))
              AND ({Target}::text IS NULL OR o.id::text={Target})
              AND (o.customer_name ILIKE {Pattern} OR o.status ILIKE {Pattern} OR o.inbox_cursor::text ILIKE {Pattern})
            ORDER BY o.status IN ('completed','cancelled','refunded','expired'),o.slot_start DESC,o.id LIMIT {Limit} OFFSET {Offset}
            """,
            r =>
            {
                var status = r.GetString(2);
                var method = r.GetString(3);
                var next = status switch
                {
                    "paid" => new DeskAction("accept", "Accept order", []),
                    "accepted" => new DeskAction("pick", "Start picking", []),
                    "picking" => new DeskAction("ready", "Confirm picks and mark ready", [], true),
                    "ready" when method == "delivery" => new DeskAction("dispatch", "Send out for delivery", [], true),
                    "ready" or "out_for_delivery" => new DeskAction("complete", "Confirm handover", [], true),
                    _ => null,
                };
                var state = status == "refunded" ? "Order closed" : status.Replace('_', ' ');
                state += r.Text(15) switch
                {
                    "processed" => " · Refund processed",
                    "pending" => " · Refund queued",
                    "requested" => " · Awaiting refund confirmation",
                    "refund_due" => " · Refund due in Hubtel",
                    null when status != "refunded" => "",
                    _ => " · Check refund in Order payments",
                };
                var detail = $"{r.GetString(5)} · {method} · {r.Time(4):dd MMM HH:mm} · {state}\n{r.Text(9)}";
                var actions = new List<DeskAction>();
                if (May("order.fulfil") && next != null && r.GetString(10) == "online")
                {
                    detail += $"\n{r.GetString(11)} · {r.GetString(12)}";
                    if (r.GetBoolean(13))
                        detail += "\nContinue this order in the original service.";
                    else
                    {
                        if (status == "picking" && !r.IsDBNull(14))
                        {
                            actions.Add(PickAction(r.GetFieldValue<Guid[]>(14), r.GetFieldValue<string[]>(16)));
                            detail += "\nRecord shortages first. Confirming counts every other item as picked in full.";
                        }
                        actions.Add(next);
                        actions.Add(
                            status == "paid"
                                ? new("decline", "Decline and refund", [], true)
                                : new("cancel", "Cancel and refund", [], true)
                        );
                    }
                }
                return new DeskRow(
                    r.GetGuid(0).ToString(),
                    $"Order {r.GetInt64(1)} · {r.GetString(6)}",
                    detail,
                    Money.Format(r.GetInt64(7)),
                    r.GetString(8),
                    [.. actions]
                );
            },
            ct
        );
        return new("Check every item before handover. Cancelling restores stock and refunds the remaining payment.", [], rows);
    }

    private async Task FulfilAsync(CommandScope scope, DeskEdit edit, CancellationToken ct)
    {
        var id = Guid.Parse(edit.Id);
        if (edit.Action == "record")
        {
            await RecordPickAsync(id, edit.Values, ct);
            return;
        }
        if (edit.Action is "decline" or "cancel")
        {
            await OrderCompensation.RefundAsync(scope, id, edit.Action == "decline" ? "declined" : "cancelled", ct);
            return;
        }
        var status = edit.Action switch
        {
            "accept" => "accepted",
            "pick" => "picking",
            "ready" => "ready",
            "dispatch" => "out_for_delivery",
            "complete" => "completed",
            _ => throw Denied(),
        };
        if (status == "ready")
        {
            await Db.ExecuteAsync(
                $"""
                INSERT INTO online_order_pick(org_id,order_id,line_id,outcome,picked_thousandths,picker_id)
                SELECT org_id,order_id,id,'picked',quantity_thousandths,{Actor} FROM online_order_line
                WHERE org_id={Org} AND order_id={id} AND product_id IS NOT NULL ON CONFLICT DO NOTHING
                """,
                ct
            );
            await OrderAdjustments.SettleAsync(scope, id, ct);
        }
        await Db.ExecuteAsync(
            $"""
            UPDATE online_order SET status={status},updated_at=now(),
              accepted_at=CASE WHEN {status}='accepted' THEN now() ELSE accepted_at END,
              ready_at=CASE WHEN {status}='ready' THEN now() ELSE ready_at END,
              completed_at=CASE WHEN {status}='completed' THEN now() ELSE completed_at END
            WHERE org_id={Org} AND id={id}
            """,
            ct
        );
        await Db.ExecuteAsync(
            $"""
            INSERT INTO online_order_event(org_id,order_id,status,actor_id) VALUES({Org},{id},{status},{Actor})
            """,
            ct
        );
        if (status is "ready" or "out_for_delivery" or "completed")
            scope.Stage(new OrderTextDue(Org, id, false, status));
        if (status == "completed")
        {
            var key = $"review-{id}";
            if (await scope.ClaimAsync(key, "order-review", ct))
                scope.Stage(new CaseMoved(Org, "order-review", id, key, false));
        }
    }
}
