using System.Text.Json.Nodes;
using Shopper.Contracts;
using Shopper.Domain;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Management;

internal sealed partial record Desk
{
    public DeskOption[] Banks { get; set; } = [];

    public async Task SubmitBusinessAsync(CommandScope scope, DeskEdit edit, BusinessEvidence evidence, CancellationToken ct)
    {
        foreach (var file in evidence.Files)
        {
            if (
                await Db.ExecuteAsync(
                    $"""
                    UPDATE asset SET verified_sha256=sha256,updated_at=now() WHERE org_id={Org} AND id={file.Id}
                      AND purpose='kyb_document' AND sha256={file.Hash} AND size_bytes={file.Size} AND key={file.Key}
                      AND content_type='application/pdf' AND (actor_id={Actor} OR verified_sha256=sha256)
                    """,
                    ct
                ) != 1
            )
                throw Conflict();
        }
        if (edit.Action is "draft" or "submit")
            await SaveBusinessAsync(edit, ct);
        if (edit.Action is "submit" or "director")
            await AddDirectorAsync(edit.Values, ct);
        if (edit.Action == "remove")
            await Db.ExecuteAsync(
                $"UPDATE kyb_case SET directors=directors-{int.Parse(edit.Values["index"])},updated_at=now() WHERE org_id={Org} AND status='draft'",
                ct
            );
        if (edit.Action is not ("submit" or "send"))
            return;

        var codes = Banks.Select(b => b.Value).ToArray();
        var result = await Db.FirstAsync(
            $"""
            UPDATE kyb_case SET status='submitted',version=version+1,submitted_at=now(),updated_at=now(),
              checks=jsonb_build_array(jsonb_build_object('check','settlement_bank','ok',true)),
              expires_on=(SELECT min(expiry)::date FROM (
                SELECT d->>'cardExpiresOn' AS expiry FROM jsonb_array_elements(directors) d
                UNION ALL SELECT d->>'expiresOn' FROM jsonb_array_elements(documents) d) due)
            WHERE org_id={Org} AND status='draft' AND settlement_bank=ANY({codes})
              AND jsonb_array_length(directors) BETWEEN 1 AND 10 AND jsonb_array_length(documents)=2
            RETURNING id,version
            """,
            r => new { Id = r.GetGuid(0), Version = r.GetInt32(1) },
            ct
        ) ?? throw new RuleException("CONFLICT", "Check the payout bank and complete the business details before submitting.");
        var key = $"kyb-{Org}-{result.Version}";
        if (!await scope.ClaimAsync(key, "kyb", ct))
            throw Conflict();
        scope.Stage(new CaseMoved(Org, "kyb", Org, key, false));
        await scope.AuditAsync(
            "kyb.submit",
            new AuditDetails(new JsonObject { ["version"] = result.Version }) { Entity = "kyb_case", EntityId = result.Id },
            ct
        );
    }

    private async Task SaveBusinessAsync(DeskEdit edit, CancellationToken ct)
    {
        var fields = edit.Values;
        if (
            fields["businessName"].Length > 200
            || fields["registrationNumber"].Length > 40
            || fields["tin"].Length > 20
            || fields["settlementBank"].Length > 20
            || fields["settlementAccount"].Length > 30
            || !fields["settlementAccount"].All(char.IsAsciiDigit)
        )
            throw new RuleException("MALFORMED", "Check the business details and use digits only for the payout account.");
        var tin = fields["tin"].ToUpperInvariant();
        DateOnly? registration = fields["registrationExpiresOn"] == "" ? null : Date(fields["registrationExpiresOn"]);
        DateOnly? tax = fields["tinExpiresOn"] == "" ? null : Date(fields["tinExpiresOn"]);
        var saved = await Db.ExecuteAsync(
            $"""
            INSERT INTO kyb_case(org_id,business_name,registration_number,tin,settlement_bank,settlement_account,documents)
            VALUES ({Org},{fields["businessName"]},{fields["registrationNumber"]},{tin},
                {fields["settlementBank"]},{fields["settlementAccount"]},
                jsonb_build_array(jsonb_build_object('kind','registration_certificate','assetId',{fields["registrationAssetId"]},
                  'expiresOn',{registration}::date),jsonb_build_object('kind','tin_certificate','assetId',{fields["tinAssetId"]},
                  'expiresOn',{tax}::date)))
            ON CONFLICT (org_id) DO UPDATE SET status='draft',business_name=excluded.business_name,
                registration_number=excluded.registration_number,tin=excluded.tin,settlement_bank=excluded.settlement_bank,
                settlement_account=excluded.settlement_account,documents=excluded.documents,
                directors=CASE WHEN {edit.Action == "submit"} THEN excluded.directors ELSE kyb_case.directors END,
                submitted_at=NULL,expires_on=NULL,checks=excluded.checks,reviewer_id=NULL,decision_note=NULL,
                decided_at=NULL,renewal_sent_at=NULL,updated_at=now()
            WHERE kyb_case.status NOT IN ('submitted','in_review')
              AND (kyb_case.subaccount_code IS NULL OR (kyb_case.settlement_bank=excluded.settlement_bank
                AND kyb_case.settlement_account=excluded.settlement_account))
            """,
            ct
        );
        if (saved != 1)
            throw new RuleException("CONFLICT", "Keep the existing payout account or contact support to change it.");
    }

    private async Task AddDirectorAsync(Dictionary<string, string> fields, CancellationToken ct)
    {
        if (fields["director"].Length > 120 || fields["ghanaCard"].Length > 20)
            throw new RuleException("MALFORMED", "Check the director's name and Ghana Card number.");
        var card = fields["ghanaCard"].ToUpperInvariant();
        var date = Date(fields["cardExpiresOn"]);
        var asset = fields["cardAssetId"];
        var saved = await Db.ExecuteAsync(
            $"""
            UPDATE kyb_case SET updated_at=now(),directors=directors || jsonb_build_object(
                'name',{fields["director"]},'ghanaCard',{card},'cardExpiresOn',{date},'cardAssetId',{asset})
            WHERE org_id={Org} AND status='draft' AND jsonb_array_length(directors)<10
              AND NOT EXISTS (SELECT FROM jsonb_array_elements(directors) d
                WHERE d->>'ghanaCard'={card} OR d->>'cardAssetId'={asset})
              AND NOT EXISTS (SELECT FROM jsonb_array_elements(documents) d WHERE d->>'assetId'={asset})
            """,
            ct
        );
        if (saved != 1)
            throw new RuleException("CONFLICT", "Choose a different director and upload their own Ghana Card.");
    }
}
