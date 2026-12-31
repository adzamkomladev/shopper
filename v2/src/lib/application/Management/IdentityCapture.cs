using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Shopper.Contracts;
using Shopper.Domain;
using Shopper.Domain.Customers;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Management;

internal sealed partial record Desk
{
    private async Task OpenIdentityAsync(CommandScope scope, DeskEdit edit, CancellationToken ct)
    {
        var subject = Guid.Parse(edit.Id);
        var credit = edit.Section == "customers";
        long? limit = credit ? Amount(edit.Values["limit"]) : null;
        if (limit is { } amount && (amount <= 0 || amount % Money.Pesewa != 0))
            throw new RuleException("LIMIT_INVALID", "Enter a positive credit limit in cedis and pesewas.");
        var phone = credit
            ? await Db.FirstAsync($"SELECT phone FROM customer WHERE org_id={Org} AND id={subject}", r => r.GetString(0), ct)
            : edit.Values["phone"];
        if (CustomerFields.NormalPhone(phone) is not { } number)
            throw new RuleException("PHONE", "Enter a Ghana phone number.");
        Guid? role = credit ? null : Guid.Parse(edit.Values["role"]);
        var id = Guid.CreateVersion7();
        if (
            await Db.ExecuteAsync(
                $"""
                INSERT INTO kyc_case(org_id,id,customer_id,member_id,purpose,requested_limit,requested_role_id,phone,opened_by,
                  otp_sends,otp_digest,otp_expires_at)
                SELECT {Org},{id},{(credit ? subject : (Guid?)null)},{(credit ? (Guid?)null : subject)},{(
                    credit ? "credit" : "role"
                )},
                  {limit},{role},{number},{Actor},1,{CodeDigest(id, 1)},now()+interval '10 minutes'
                WHERE NOT EXISTS (SELECT FROM kyc_case WHERE org_id={Org} AND status IN ('otp_sent','id_needed','review')
                  AND CASE WHEN {credit} THEN customer_id ELSE member_id END={subject})
                """,
                ct
            ) == 0
        )
            throw new RuleException("CASE_OPEN", "This person already has an open case. Continue in Identity checks.");
        if (!await scope.ClaimAsync(id.ToString(), "kyc", ct))
            throw Conflict();
        scope.Stage(new IdentityCodeRequested(Org, id, 1));
        scope.Stage(new CaseMoved(Org, "kyc", id, id.ToString(), false));
        await scope.AuditAsync("kyc.open", CaseAudit(id, new JsonObject { ["subjectId"] = edit.Id, ["send"] = 1 }), ct);
    }

    private async Task ResendAsync(CommandScope scope, Guid id, CancellationToken ct)
    {
        var next = await Db.FirstAsync(
            $"""
            SELECT otp_sends+1 FROM kyc_case WHERE org_id={Org} AND id={id} AND status='otp_sent'
              AND otp_expires_at>now() AND otp_sends<3
            """,
            r => r.GetInt32(0),
            ct
        );
        if (next == 0)
            throw Conflict();
        await Db.ExecuteAsync(
            $"""
            UPDATE kyc_case SET otp_sends={next},otp_attempts=0,otp_digest={CodeDigest(id, next)},
              otp_expires_at=now()+interval '10 minutes',updated_at=now() WHERE org_id={Org} AND id={id}
            """,
            ct
        );
        scope.Stage(new IdentityCodeRequested(Org, id, next));
        scope.Stage(new CaseMoved(Org, "kyc", id, id.ToString(), true));
    }

    private string CodeDigest(Guid id, int send) => Site.Token("kyc-otp", id, Site.Code("kyc-code", id, send));

    internal async Task<bool> VerifyCodeAsync(CommandScope scope, DeskEdit edit, CancellationToken ct)
    {
        var id = Guid.Parse(edit.Id);
        var code = edit.Values["code"];
        if (code.Length != 6 || !code.All(char.IsAsciiDigit))
            throw new RuleException("MALFORMED", "Enter the six digits in the latest text.");
        var expected = await Db.FirstAsync(
            $"""
            SELECT otp_digest FROM kyc_case WHERE org_id={Org} AND id={id} AND status='otp_sent'
              AND otp_expires_at>now() AND otp_attempts<5 FOR UPDATE
            """,
            r => r.Text(0),
            ct
        ) ?? throw Conflict();
        var match = CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(expected),
            Encoding.UTF8.GetBytes(Site.Token("kyc-otp", id, code))
        );
        if (match)
        {
            await Db.ExecuteAsync(
                $"""
                UPDATE kyc_case SET status='id_needed',otp_digest=NULL,decision_due_at=now()+interval '7 days',updated_at=now()
                WHERE org_id={Org} AND id={id}
                """,
                ct
            );
            scope.Stage(new CaseMoved(Org, "kyc", id, id.ToString(), true));
        }
        else
            await Db.ExecuteAsync(
                $"UPDATE kyc_case SET otp_attempts=otp_attempts+1,updated_at=now() WHERE org_id={Org} AND id={id}",
                ct
            );
        await scope.AuditAsync("kyc.otp.check", CaseAudit(id, new JsonObject { ["verified"] = match }), ct);
        return match;
    }

    private static AuditDetails CaseAudit(Guid id, JsonObject payload) => new(payload) { Entity = "kyc_case", EntityId = id };

    private async Task IdentifyAsync(CommandScope scope, DeskEdit edit, CancellationToken ct)
    {
        var id = Guid.Parse(edit.Id);
        var name = edit.Values.GetValueOrDefault("name");
        var type = edit.Values.GetValueOrDefault("type");
        string? mask = null;
        string? fingerprint = null;
        if (type is not null)
        {
            var number = string.Concat(edit.Values["number"].Where(c => !char.IsWhiteSpace(c))).ToUpperInvariant();
            var valid = type switch
            {
                "ghana_card" => GhanaCard().IsMatch(number),
                "passport" => number.Length is >= 6 and <= 9 && number.All(char.IsAsciiLetterOrDigit),
                "voter_id" => number.Length == 10 && number.All(char.IsAsciiDigit),
                "drivers_licence" => number.Length is >= 6 and <= 20 && number.All(c => char.IsAsciiLetterOrDigit(c) || c == '-'),
                _ => false,
            };
            if (!valid || name is not { Length: > 0 and <= 200 })
                throw new RuleException("MALFORMED", "Check the document type, ID number and full name.");
            mask = type == "ghana_card" ? $"GHA-•••••••{number[^4..]}" : new string('•', number.Length - 2) + number[^2..];
            fingerprint = Site.IdentityFingerprint(type, number);
        }
        if (
            await Db.ExecuteAsync(
                $"""
                UPDATE kyc_case SET status='review',full_name={name},id_type={type},id_fingerprint={fingerprint},id_masked={mask},
                  decision_due_at=now()+interval '7 days',updated_at=now()
                WHERE org_id={Org} AND id={id} AND status='id_needed' AND decision_due_at>now()
                """,
                ct
            ) != 1
        )
            throw Conflict();
        scope.Stage(new CaseMoved(Org, "kyc", id, id.ToString(), true));
    }

    [GeneratedRegex(@"\AGHA-[0-9]{9}-[0-9]\z")]
    private static partial Regex GhanaCard();
}
