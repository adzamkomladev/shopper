using System.Text.Json.Nodes;
using Shopper.Application.Workflows;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Billing;

public sealed partial class BillingFlow
{
    private async Task<CaseWait> FollowAsync(
        CommandScope scope,
        Guid invoice,
        string key,
        DateTimeOffset due,
        CancellationToken ct
    )
    {
        if (checkout is null)
            return new CaseWait();
        foreach (var days in new[] { 0, 3, 7, 14 })
        {
            var when = due.AddDays(days);
            if (when > DateTimeOffset.UtcNow)
                return new CaseWait(when);
            var step = days switch
            {
                0 => "publish",
                14 => "read_only",
                _ => $"reminder-{days}",
            };
            var retry = await CheckoutAttempts.StepAsync(
                scope,
                new Checkpoint(key, Kind, step, days == 14 ? "completed" : "waiting"),
                days == 0 ? "billing.invoice.published" : "billing.invoice.dunned",
                async current =>
                {
                    if (days == 0)
                        await checkout.InvoiceAsync(current, invoice, ct);
                    if (days is 3 or 7)
                        await current.Db.ExecuteAsync(
                            $"UPDATE invoice SET reminders=reminders+1,updated_at=now() WHERE org_id={scope.OrgId} AND id={invoice}",
                            ct
                        );
                    if (days == 14)
                        await current.Db.ExecuteAsync(
                            $"UPDATE subscription SET status='read_only',updated_at=now() WHERE org_id={scope.OrgId}",
                            ct
                        );
                    await checkout.NotifyAsync(current, invoice, step, ct);
                    var output = new JsonObject { ["id"] = invoice.ToString(), ["step"] = step };
                    return new Outcome<JsonObject>(output, new AuditDetails(output) { Entity = "invoice", EntityId = invoice });
                },
                ct
            );
            if (retry is not null)
                return retry;
        }
        return CaseWait.Done;
    }
}
