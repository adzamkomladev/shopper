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
public sealed record OrderText(Guid OrgId, Guid OrderId, bool Review) : IQueueJob;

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
        if (!texts.Ready || job.Review && (site.LinkSecret is not { Length: >= 32 } || site.Origin is null))
            return;
        await using var db = await source.OpenConnectionAsync(ct);
        var order = await db.FirstAsync(
            $"""
            SELECT o.customer_phone,s.name,s.slug,o.receipt_number,o.gross,o.completed_at,o.slot_start,o.fulfilment,b.name
            FROM online_order o JOIN org s ON s.id=o.org_id JOIN branch b ON b.org_id=o.org_id AND b.id=o.branch_id
            WHERE o.org_id={job.OrgId} AND o.id={job.OrderId} AND (
              ({job.Review} AND o.status='completed' AND o.completed_at>now()-interval '9 days'
               AND o.completed_at<=now()-interval '48 hours' AND o.review_asked_at IS NULL
               AND NOT EXISTS(SELECT FROM order_review r WHERE r.org_id=o.org_id AND r.order_id=o.id))
              OR (NOT {job.Review} AND o.paid_at IS NOT NULL AND o.sms_sent_at IS NULL))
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
                Where = r.GetString(7) == "delivery" ? "Delivery" : $"Collect at {r.GetString(8)}",
            },
            ct
        );
        if (order is null)
            return;
        await db.CloseAsync();
        var message = job.Review
            ? $"{order.Shop}: How was your order? {reviews.Link(job.OrgId, job.OrderId, order.Slug, order.Completed!.Value.AddDays(9))}"
            : $"{order.Shop}: Order {order.Number} paid ({Money.Format(order.Total)}). {order.Where} on {order.Slot.UtcDateTime:dd MMM, HH:mm}.";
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
}
