using System.Text.Json.Nodes;
using Npgsql;
using Runwick;
using Shopper.Application.Orders;
using Shopper.Application.Store;
using Shopper.Application.Verification;
using Shopper.Domain;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Jobs;

[JobName("order.text")]
public sealed record OrderText(Guid OrgId, Guid OrderId, bool Review, string? Status = null) : IQueueJob;

internal sealed class OrderTextHandler(
    NpgsqlDataSource source,
    PublicSite site,
    TextService texts,
    Sms sms,
    Reviews reviews,
    CommandRunner commands,
    AppVersion version
) : IJobHandler<OrderText>
{
    public async Task HandleAsync(OrderText job, CancellationToken ct)
    {
        if (!texts.Ready || job.Review && (site.LinkSecret is not { Length: >= 32 } || site.Storefront is null))
            return;
        await using var db = await source.OpenConnectionAsync(ct);
        if (await Departure.ReadAsync(db, job.OrgId, null, ct) is not null)
            return;
        if (job.Status is { } status)
        {
            await TellAsync(db, job, status, ct);
            return;
        }
        var order = await db.FirstAsync(
            $"""
            SELECT o.customer_phone,s.name,s.slug,o.receipt_number,o.gross,o.completed_at,o.slot_start,o.fulfilment,b.name
            FROM online_order o JOIN org s ON s.id=o.org_id JOIN branch b ON b.org_id=o.org_id AND b.id=o.branch_id
            WHERE o.org_id={job.OrgId} AND o.id={job.OrderId} AND o.channel='online' AND (
              ({job.Review} AND o.status='completed' AND o.completed_at>now()-interval '9 days'
               AND o.completed_at<=now()-interval '48 hours' AND o.review_asked_at IS NULL
               AND NOT EXISTS(SELECT FROM order_review r WHERE r.org_id=o.org_id AND r.order_id=o.id))
              OR (NOT {job.Review} AND o.status IN ('paid','accepted','picking') AND o.paid_at IS NOT NULL AND o.sms_sent_at IS NULL))
            """,
            r => new
            {
                Phone = r.GetString(0),
                Shop = r.GetString(1),
                Slug = r.GetString(2),
                Number = r.Text(3),
                Total = r.GetInt64(4),
                Completed = r.Maybe<DateTimeOffset>(5),
                Slot = r.Time(6),
                Where = r.GetString(7) == "delivery" ? "Delivery" : $"Pickup at {r.GetString(8)}",
            },
            ct
        );
        if (order is null)
            return;
        await db.CloseAsync();
        var message = job.Review
            ? $"{order.Shop}: How was your order? {reviews.Link(job.OrgId, job.OrderId, order.Slug, order.Completed!.Value.AddDays(9))}"
            : $"{order.Shop}: Order {order.Number} paid ({Money.Format(order.Total)}). {order.Where} scheduled for {order.Slot.UtcDateTime:dd MMM, HH:mm}.";
        await sms.SendAsync(order.Phone, message, ct);
        await commands.RunAsync(
            job.Review ? "review.asked" : "order.confirmation.sms",
            new CommandContext(job.OrgId, version.Value),
            async scope =>
            {
                var sent = job.Review
                    ? await scope.Db.ExecuteAsync(
                        $"""
                        UPDATE online_order SET review_asked_at=now() WHERE org_id={job.OrgId} AND id={job.OrderId} AND review_asked_at IS NULL
                        """,
                        ct
                    )
                    : await scope.Db.ExecuteAsync(
                        $"""
                        UPDATE online_order SET sms_sent_at=now() WHERE org_id={job.OrgId} AND id={job.OrderId} AND sms_sent_at IS NULL
                        """,
                        ct
                    );
                return new Outcome<bool>(
                    true,
                    sent == 0 ? null : new AuditDetails(new JsonObject { ["orderId"] = job.OrderId.ToString() })
                );
            },
            ct
        );
    }

    // A queued pickup or dispatch message expires as soon as the order moves on.
    private async Task TellAsync(NpgsqlConnection db, OrderText job, string status, CancellationToken ct)
    {
        var order = await db.FirstAsync(
            $"""
            SELECT o.customer_phone,s.name,coalesce(o.receipt_number,o.inbox_cursor::text),o.fulfilment,b.name,
              (SELECT r.status FROM order_refund r JOIN order_payment p ON p.org_id=r.org_id AND p.id=r.order_payment_id
               WHERE p.org_id=o.org_id AND p.order_id=o.id AND r.reason NOT IN ('late_payment','duplicate_payment')
               ORDER BY r.status='processed',r.created_at DESC LIMIT 1),
              (SELECT coalesce(r.amount,0) FROM online_order_adjustment a
               LEFT JOIN order_refund r ON r.org_id=a.org_id AND r.id=a.refund_id
               WHERE a.org_id=o.org_id AND a.order_id=o.id)
            FROM online_order o JOIN org s ON s.id=o.org_id JOIN branch b ON b.org_id=o.org_id AND b.id=o.branch_id
            JOIN online_order_event e ON e.org_id=o.org_id AND e.order_id=o.id AND e.status=o.status
            WHERE o.org_id={job.OrgId} AND o.id={job.OrderId} AND o.status={status}
              AND o.channel='online' AND e.notified_at IS NULL
            """,
            r => new
            {
                Phone = r.GetString(0),
                Shop = r.GetString(1),
                Number = r.GetString(2),
                Method = r.GetString(3),
                Branch = r.GetString(4),
                Refund = r.Text(5),
                Adjustment = r.Maybe<long>(6),
            },
            ct
        );
        if (order is null)
            return;
        var message = status switch
        {
            "ready" when order.Method == "pickup" => $"is ready for pickup at {order.Branch}.",
            "out_for_delivery" when order.Method == "delivery" => "is on its way to you.",
            "completed" when order.Method == "delivery" => "was delivered. Thank you!",
            "refunded" => order.Refund switch
            {
                "processed" => "was cancelled. Your refund has been processed.",
                "pending" or "requested" => "was cancelled. Your refund is pending. Check your order page for updates.",
                _ => "was cancelled. Please contact the shop about your refund.",
            },
            _ => null,
        };
        if (message is null)
            return;
        if (status is "ready" or "out_for_delivery" && order.Adjustment is { } amount)
            message +=
                amount == 0
                    ? " Your items changed at no extra cost."
                    : $" Your items changed. Check your order page for the {Money.Format(amount)} refund.";
        await db.CloseAsync();
        await sms.SendAsync(order.Phone, $"{order.Shop}: Order {order.Number} {message}", ct);
        await commands.RunAsync(
            "order.status.told",
            new CommandContext(job.OrgId, version.Value),
            async scope =>
            {
                var sent = await scope.Db.ExecuteAsync(
                    $"""
                    UPDATE online_order_event SET notified_at=now()
                    WHERE org_id={job.OrgId} AND order_id={job.OrderId} AND status={status} AND notified_at IS NULL
                    """,
                    ct
                );
                var audit = new AuditDetails(new JsonObject { ["orderId"] = job.OrderId.ToString(), ["status"] = status })
                {
                    Entity = "online_order",
                    EntityId = job.OrderId,
                };
                return new Outcome<bool>(true, sent == 0 ? null : audit);
            },
            ct
        );
    }
}
