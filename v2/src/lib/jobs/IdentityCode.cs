using Npgsql;
using Runwick;
using Shopper.Application.Store;
using Shopper.Application.Verification;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Jobs;

[JobName("kyc.code")]
public sealed record IdentityCode(Guid OrgId, Guid Case, int Send) : IQueueJob;

internal sealed class IdentityCodeHandler(NpgsqlDataSource source, PublicSite site, TextService texts, Sms sms)
    : IJobHandler<IdentityCode>
{
    public async Task HandleAsync(IdentityCode job, CancellationToken ct)
    {
        if (site.LinkSecret is not { Length: >= 32 } || !texts.Ready)
            throw new InvalidOperationException("Set up SMS and the link secret to send identity codes.");
        await using var db = await source.OpenConnectionAsync(ct);
        if (await Departure.ReadAsync(db, job.OrgId, null, ct) is not null)
            return;
        var code = site.Code("kyc-code", job.Case, job.Send);
        var recipient = await db.FirstAsync(
            $"""
            SELECT k.phone,o.name FROM kyc_case k JOIN org o ON o.id=k.org_id
            WHERE k.org_id={job.OrgId} AND k.id={job.Case} AND k.otp_sends={job.Send}
              AND k.status='otp_sent' AND k.otp_attempts<5 AND k.otp_expires_at>now()
              AND k.otp_digest={site.Token("kyc-otp", job.Case, code)}
            """,
            r => new { Phone = r.GetString(0), Shop = r.GetString(1) },
            ct
        );
        if (recipient is null)
            return;
        await db.CloseAsync();
        await sms.SendAsync(
            recipient.Phone,
            $"{code} is your {recipient.Shop} identity check code. It expires in 10 minutes.",
            ct
        );
    }
}
