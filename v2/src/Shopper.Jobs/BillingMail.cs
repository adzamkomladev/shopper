using Npgsql;
using Runwick;
using Shopper.Application.Billing;
using Shopper.Application.Verification;
using Shopper.Domain;
using Shopper.Persistence;

namespace Shopper.Jobs;

[JobName("billing.mail")]
public sealed record BillingMail(Guid OrgId, Guid Delivery, Guid Owner, Guid Bill, string Kind) : IQueueJob;

internal sealed class BillingMailHandler(NpgsqlDataSource source, PublicSite site, PublicMail mail) : IJobHandler<BillingMail>
{
    public async Task HandleAsync(BillingMail job, CancellationToken ct)
    {
        await using var db = await source.OpenConnectionAsync(ct);
        var owner = await db.FirstAsync(
            $"""
            SELECT u.email,o.name FROM member m JOIN role r ON r.org_id=m.org_id AND r.id=m.role_id
            JOIN "user" u ON u.org_id=m.org_id AND u.id=m.user_id JOIN org o ON o.id=m.org_id
            WHERE m.org_id={job.OrgId} AND m.user_id={job.Owner} AND m.deactivated_at IS NULL AND r.protected_owner
            """,
            r => (Email: r.GetString(0), Shop: r.GetString(1)),
            ct
        );
        if (owner.Email is null)
            return;
        var bill = await db.FirstAsync(
            $"""
            SELECT period_start::text||' to '||period_end::text,amount,vat,checkout_url,status FROM invoice
            WHERE org_id={job.OrgId} AND id={job.Bill} AND {job.Kind}<>'renewal'
            UNION ALL
            SELECT renews_until::text,amount,vat,checkout_url,status FROM licence_purchase
            WHERE org_id={job.OrgId} AND id={job.Bill} AND kind='renewal' AND {job.Kind}='renewal'
            """,
            r => new
            {
                Period = r.GetString(0),
                Amount = r.GetInt64(1),
                Vat = r.GetInt64(2),
                Url = r.Text(3),
                Status = r.GetString(4),
            },
            ct
        );
        if (bill is null || (bill.Status != "open" && job.Kind != "publish"))
            return;
        await db.CloseAsync();
        var subject = job.Kind switch
        {
            "renewal" => "Renew your Box support",
            "publish" => "Your Shopper invoice",
            "read_only" => "Your back office is read-only",
            _ => "Your Shopper invoice is unpaid",
        };
        var detail = job.Kind switch
        {
            "renewal" =>
                $"Support ends on {bill.Period}. Renew to keep updates and Online Orders. Your box keeps selling without renewal.",
            "read_only" => $"Your invoice for {bill.Period} is 14 days overdue. Pay to restore access. Your tills keep selling.",
            _ => $"Billing period {bill.Period}. Payment status: {bill.Status}.",
        };
        var link = bill.Status == "open" ? BillingCheckout.Verified(bill.Url) : null;
        link ??= new Uri(site.Origin!, "/manage?section=billing").ToString();
        await mail.SendAsync(
            job.Delivery,
            owner.Email,
            $"{owner.Shop}: {subject}",
            $"{detail}\nTotal {Money.Format(bill.Amount)}, including {Money.Format(bill.Vat)} VAT.\n\n{link}",
            ct
        );
    }
}
