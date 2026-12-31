using Runwick;
using Shopper.Application.Reports;
using Shopper.Application.Store;
using Shopper.Application.Verification;
using Shopper.Domain;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Jobs;

[JobName("statement.deliver")]
public sealed record DeliverStatement(Guid OrgId, Guid Delivery) : IQueueJob;

internal sealed class StatementHandler(
    Statements statements,
    PublicSite site,
    PublicMail mail,
    TextService texts,
    Sms sms,
    AppVersion version
) : IJobHandler<DeliverStatement>
{
    public async Task HandleAsync(DeliverStatement job, CancellationToken ct)
    {
        var context = new CommandContext(job.OrgId, version.Value);
        // A standalone box has no public link host. Its delivery rows stay queued.
        if (site.Origin is null && site.LinkSecret is null)
            return;
        string? reference;
        try
        {
            if (site.Origin is null)
                throw new InvalidOperationException("Set up the public shop address to deliver statements.");
            var delivery = await statements.PendingAsync(context, job.Delivery, ct);
            if (delivery is null)
                return;
            var doc = delivery.Document;
            var url = new Uri(site.Origin, $"/statement/{delivery.Token}");
            var summary =
                $"{doc.Shop.Name} statement to {doc.Period.To:yyyy-MM-dd}. Closing balance {Money.Format(doc.Closing)}. {url}";
            if (delivery.Channel == "email" && site.CanRegister)
                reference = await mail.SendAsync(
                    job.Delivery,
                    delivery.Recipient,
                    $"Your statement from {doc.Shop.Name}",
                    summary,
                    ct,
                    doc.Pdf(),
                    $"statement-{doc.Period.From:yyyy-MM-dd}-{doc.Period.To:yyyy-MM-dd}.pdf"
                );
            else if (delivery.Channel == "sms" && texts.Ready)
                reference = await sms.SendAsync(delivery.Recipient, summary, ct);
            else
                throw new InvalidOperationException("Set up statement delivery for this channel.");
        }
        catch (Exception failed)
            when (!ct.IsCancellationRequested
                && failed
                    is InvalidOperationException
                        or HttpRequestException
                        or TaskCanceledException
                        or System.Text.Json.JsonException
            )
        {
            await statements.RecordDeliveryAsync(context, job.Delivery, false, null, ct);
            throw;
        }
        await statements.RecordDeliveryAsync(context, job.Delivery, true, reference, ct);
    }
}
