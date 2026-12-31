using System.Text.Json.Nodes;
using Shopper.Application.Verification;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Reports;

public sealed record StatementDue(Guid OrgId, Guid Delivery) : Job(OrgId);

public sealed record StatementDelivery(string Channel, string Recipient, string Token, StatementDocument Document);

public sealed partial class Statements
{
    // Build the same document the customer can open, without spending a public view or queueing credentials.
    public Task<StatementDelivery?> PendingAsync(CommandContext context, Guid id, CancellationToken ct) =>
        commands.RunAsync<StatementDelivery?>(
            "statement.delivery.prepare",
            context,
            async scope =>
            {
                var row = await scope.Db.FirstAsync(
                    $"""
                    SELECT d.channel,l.id,l.customer_id,l.period_from,l.period_to,l.expires_at,o.name,c.name,c.phone,c.email
                    FROM statement_delivery d JOIN org o ON o.id=d.org_id
                    JOIN customer c ON c.org_id=d.org_id AND c.id=d.customer_id
                    JOIN statement_link l ON l.org_id=d.org_id AND l.id=d.link_id AND l.customer_id=d.customer_id
                      AND l.period_from=d.period_from AND l.period_to=d.period_to
                    WHERE d.org_id={scope.OrgId} AND d.id={id} AND d.status<>'sent' AND d.channel IN ('sms','email')
                      AND c.archived_at IS NULL AND c.merged_into_id IS NULL AND l.revoked_at IS NULL AND l.expires_at>now()
                    """,
                    r => new
                    {
                        Channel = r.GetString(0),
                        Key = new StatementKey(
                            r.GetGuid(1),
                            scope.OrgId,
                            r.GetGuid(2),
                            r.GetFieldValue<DateOnly>(3),
                            r.GetFieldValue<DateOnly>(4),
                            r.Time(5).ToUnixTimeMilliseconds()
                        ),
                        Shop = r.GetString(6),
                        Customer = new StatementCustomer(r.GetString(7), r.GetString(8)),
                        Email = r.Text(9),
                    },
                    ct
                );
                if (row is null)
                    return new(null, null);
                var recipient = row.Channel == "sms" ? row.Customer.Phone : row.Email;
                if (string.IsNullOrWhiteSpace(recipient))
                    return new(null, null);
                if (secret is not { Length: >= 32 })
                    throw new InvalidOperationException("Configure the statement link key before delivery.");
                var token = SignedLink.Create(secret, row.Key, StatementJson.Default.StatementKey);
                var document = await DocumentAsync(scope, row.Key, row.Shop, row.Customer, ct);
                return new(new(row.Channel, recipient, token, document), null);
            },
            ct
        );

    public Task RecordDeliveryAsync(CommandContext context, Guid id, bool sent, string? reference, CancellationToken ct) =>
        commands.RunAsync(
            sent ? "statement.delivery.sent" : "statement.delivery.failed",
            context,
            async scope =>
            {
                var status = sent ? "sent" : "failed";
                var changed = await scope.Db.ExecuteAsync(
                    $"""
                    UPDATE statement_delivery SET status={status},provider_reference={reference},updated_at=now()
                    WHERE org_id={scope.OrgId} AND id={id} AND status NOT IN ('sent',{status})
                    """,
                    ct
                );
                return new Outcome<bool>(
                    changed == 1,
                    changed == 1
                        ? new AuditDetails(new JsonObject { ["deliveryId"] = id.ToString(), ["status"] = status })
                        {
                            Entity = "statement_delivery",
                            EntityId = id,
                        }
                        : null
                );
            },
            ct
        );
}
