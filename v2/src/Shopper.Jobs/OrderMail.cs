using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Npgsql;
using Runwick;
using Shopper.Application.Verification;
using Shopper.Domain;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Jobs;

[JobName("order.confirmation")]
public sealed record OrderMail(Guid OrgId, Guid OrderId) : IQueueJob;

internal sealed class OrderMailHandler(
    NpgsqlDataSource source,
    PublicSite site,
    PublicMail mail,
    CommandRunner commands,
    AppVersion version
) : IJobHandler<OrderMail>
{
    public async Task HandleAsync(OrderMail job, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(site.Key) || string.IsNullOrEmpty(site.From))
            return;
        await using var db = await source.OpenConnectionAsync(ct);
        if (await Departure.ReadAsync(db, job.OrgId, null, ct) is not null)
            return;
        var order = await db.FirstAsync(
            $"""
            SELECT email,receipt_number,gross,receipt->'header'->>'org',r.pdf,r.sha256 FROM online_order o JOIN order_receipt r ON r.org_id=o.org_id AND r.order_id=o.id
            WHERE o.org_id={job.OrgId} AND o.id={job.OrderId} AND email IS NOT NULL AND paid_at IS NOT NULL AND email_sent_at IS NULL
              AND o.channel='online' AND o.status IN ('paid','accepted','picking','ready','out_for_delivery','completed')
            """,
            r => new
            {
                Email = r.GetString(0),
                Number = r.GetString(1),
                Gross = r.GetInt64(2),
                Shop = r.GetString(3),
                Pdf = r.GetFieldValue<byte[]>(4),
                Hash = r.GetString(5),
            },
            ct
        );
        if (order is null)
            return;
        await db.CloseAsync();
        if (Convert.ToHexStringLower(SHA256.HashData(order.Pdf)) != order.Hash)
            throw new RuleException("CONFLICT", "Order receipt has changed.");
        await mail.SendAsync(
            job.OrderId,
            order.Email,
            $"Your order {order.Number} from {order.Shop}",
            $"Payment received for {order.Number}. Total {Money.Format(order.Gross)}. Your receipt is attached. Check your order page for updates.",
            ct,
            order.Pdf
        );
        await commands.RunAsync(
            "order.confirmation",
            new CommandContext(job.OrgId, version.Value),
            async scope =>
            {
                var sent = await scope.Db.ExecuteAsync(
                    $"""
                    UPDATE online_order SET email_sent_at=now() WHERE org_id={scope.OrgId} AND id={job.OrderId} AND email_sent_at IS NULL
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
