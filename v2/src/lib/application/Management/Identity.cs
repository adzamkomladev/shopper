using System.Text.Json.Nodes;
using Shopper.Application.Customers;
using Shopper.Contracts;
using Shopper.Domain;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Management;

internal sealed partial record Desk
{
    private async Task<Section> IdentityAsync(CancellationToken ct)
    {
        var roles = May("role.write") ? await AssignableAsync(ct) : [];
        var approve = May("kyc.approve");
        var rows = await Db.QueryAsync(
            $"""
            SELECT k.id,coalesce(k.full_name,c.name,u.name),right(k.phone,4),k.purpose,k.status,k.decision_due_at,k.id_masked,
              k.id_type,k.requested_limit,k.requested_role_id,r.name,m.role_id,
              concat_ws('/',CASE WHEN k.status='otp_sent' THEN 'otp-'||k.otp_sends ELSE k.xmin::text END,c.xmin::text,m.xmin::text),
              (CASE WHEN k.status='otp_sent' THEN k.otp_expires_at ELSE k.decision_due_at END)<=now(),
              EXISTS(SELECT FROM workflow_run w WHERE w.org_id=k.org_id AND w.instance_id=k.id::text
                AND w.type='kyc' AND w.engine IS NULL AND w.status IN ('waiting','running','compensating')),
              EXISTS(SELECT FROM kyc_case other WHERE other.org_id=k.org_id AND other.id<>k.id
                AND other.id_fingerprint=k.id_fingerprint AND (other.customer_id,other.member_id) IS DISTINCT FROM (k.customer_id,k.member_id)),
              coalesce(c.name,u.name),k.otp_attempts,k.otp_sends,k.otp_expires_at,o.kyc_id_types,o.kyc_id_required,
              EXISTS(SELECT FROM workflow_run w WHERE w.org_id=k.org_id AND w.instance_id=k.id::text
                AND w.type='kyc' AND w.engine='runwick' AND w.status IN ('waiting','running'))
            FROM kyc_case k
            JOIN org o ON o.id=k.org_id
            LEFT JOIN customer c ON c.org_id=k.org_id AND c.id=k.customer_id
            LEFT JOIN "user" u ON u.org_id=k.org_id AND u.id=k.member_id
            LEFT JOIN member m ON m.org_id=k.org_id AND m.user_id=k.member_id AND m.deactivated_at IS NULL
            LEFT JOIN role r ON r.org_id=k.org_id AND r.id=k.requested_role_id
            WHERE k.org_id={Org} AND ({Target}::text IS NULL OR k.id::text={Target})
              AND ({approve} OR (k.purpose='credit' AND {May("customer.manage")}) OR (k.purpose='role' AND {May("role.write")}))
              AND (k.full_name ILIKE {Pattern} OR k.status ILIKE {Pattern} OR right(k.phone,4)={Search}
                OR c.name ILIKE {Pattern} OR u.name ILIKE {Pattern})
            ORDER BY (k.status IN ('review','otp_sent','id_needed')) DESC,
              CASE WHEN k.status='otp_sent' THEN k.otp_expires_at ELSE k.decision_due_at END,k.id LIMIT {Limit} OFFSET {Offset}
            """,
            r =>
            {
                var credit = r.GetString(3) == "credit";
                var request = credit ? Money.Format(r.GetInt64(8)) : r.GetString(10);
                var status = r.GetString(4);
                var detail = $"{r.Text(16)} · Phone ending {r.GetString(2)} · Requested {request}";
                if (r.Text(7) is { } document)
                    detail += $"\n{document.Replace('_', ' ')} · {r.Text(6)}";
                if (r.GetBoolean(15))
                    detail += "\nThis ID is linked to another person. Resolve the match before approving.";
                var actions = new List<DeskAction>();
                if (r.GetBoolean(14))
                    detail += "\nContinue in the service that opened this check.";
                else if (status is "otp_sent" or "id_needed" or "review" && r.Maybe<bool>(13) == true)
                    status = "expired";
                else if (
                    status is "otp_sent" or "id_needed"
                    && IdentityReady
                    && r.GetBoolean(22)
                    && May(credit ? "customer.manage" : "role.write")
                )
                {
                    if (status == "otp_sent")
                    {
                        var left = 5 - r.GetInt32(17);
                        detail += $"\nUse the latest text by {r.Time(19):HH:mm}. {left} attempts left.";
                        if (left > 0)
                            actions.Add(new("verify", "Check code", [new("code", "Six-digit code", Kind: "password")]));
                        if (r.GetInt32(18) < 3)
                            actions.Add(new("resend", "Send new code", [], true));
                    }
                    else
                    {
                        var accepted = r.GetFieldValue<string[]>(20);
                        var types = Documents.Where(d => accepted.Contains(d.Value)).ToArray();
                        if (types.Length > 0)
                            actions.Add(
                                new(
                                    "identify",
                                    "Record identity document",
                                    [
                                        Choice("type", "Document", types),
                                        new("number", "Document number", Kind: "password"),
                                        new("name", "Full name on document", r.Text(16) ?? ""),
                                    ]
                                )
                            );
                        if (!r.GetBoolean(21))
                            actions.Add(new("skip", "Send for review without ID", [], true));
                    }
                }
                else if (status == "review" && approve)
                {
                    if (r.Maybe<DateTimeOffset>(5) is { } due)
                        detail += $"\nReview by {due:dd MMM yyyy HH:mm}";
                    var note = new DeskField("note", "Reason (omit personal numbers)");
                    var fields = new List<DeskField>();
                    if (credit)
                        fields.Add(new("limit", "Approved credit limit", Money.ToInput(r.GetInt64(8)), "money"));
                    else if (
                        roles.Any(o => o.Value == r.Maybe<Guid>(11)?.ToString())
                        && roles.Any(o => o.Value == r.GetGuid(9).ToString())
                    )
                        fields.Add(Choice("role", "Approved role", [.. roles], r.GetGuid(9).ToString()));
                    if (fields.Count > 0)
                    {
                        if (!r.IsDBNull(7))
                            fields.Add(Choice("sighted", "Have you seen the original ID?", [new("no", "No"), new("yes", "Yes")]));
                        actions.Add(new("approve", "Approve request", [.. fields, note], true));
                    }
                    actions.Add(new("reject", "Reject request", [note], true));
                }
                return new DeskRow(
                    r.GetGuid(0).ToString(),
                    r.Text(1) ?? "Identity check",
                    detail,
                    status switch
                    {
                        "id_needed" => "Check ID",
                        "otp_sent" => "Check phone",
                        _ => status,
                    },
                    r.GetString(12),
                    [.. actions]
                );
            },
            ct
        );
        return new("Compare the applicant with the account, check the request and record your decision.", [], rows);
    }

    private async Task DecideIdentityAsync(CommandScope scope, DeskEdit edit, CancellationToken ct)
    {
        var id = Guid.Parse(edit.Id);
        var approve = edit.Action == "approve";
        var sighted = edit.Values.GetValueOrDefault("sighted") == "yes";
        long? limit = edit.Values.TryGetValue("limit", out var text) ? Amount(text) : null;
        Guid? role = edit.Values.TryGetValue("role", out var value) ? Guid.Parse(value) : null;
        if (limit is { } approved && (approved <= 0 || approved % Money.Pesewa != 0))
            throw new RuleException("LIMIT_INVALID", "Enter a positive credit limit in cedis and pesewas.");
        var status = approve ? "approved" : "rejected";
        var subject = await Db.FirstAsync(
            $"""
            UPDATE kyc_case SET status={status},decided_by={Actor},decided_at=now(),updated_at=now(),
              decision_note={edit.Values["note"]},approved_limit={limit},approved_role_id={role},id_sighted={sighted}
            WHERE org_id={Org} AND id={id} AND status='review' AND (decision_due_at IS NULL OR decision_due_at>now())
              AND (NOT {approve} OR id_type IS NULL OR {sighted})
            RETURNING coalesce(customer_id,member_id)
            """,
            r => r.GetGuid(0),
            ct
        );
        if (subject == Guid.Empty)
            throw new RuleException("MALFORMED", "Check the deadline and confirm you saw the original ID before approving.");
        if (limit is { } amount)
        {
            var updated = await Db.FirstAsync(
                $"""
                UPDATE customer SET credit_limit={amount},kyc_verified_at=now(),updated_at=now(),version=version+1
                WHERE org_id={Org} AND id={subject} AND archived_at IS NULL AND merged_into_id IS NULL
                RETURNING id,org_id,name,phone,kind,business_name,tin,version,archived_at,merged_into_id
                """,
                CustomerReader.Read,
                ct
            ) ?? throw Conflict();
            await SaleCustomers.PublishAsync(scope, updated, ct);
        }
        if (
            role is { } granted
            && await Db.ExecuteAsync(
                $"UPDATE member SET role_id={granted},updated_at=now() WHERE org_id={Org} AND user_id={subject} AND deactivated_at IS NULL",
                ct
            ) != 1
        )
            throw Conflict();
        if (await scope.OwnedAsync(id.ToString(), "kyc", ct) == "waiting")
            scope.Stage(new CaseMoved(Org, "kyc", id, id.ToString(), true));
        await scope.AuditAsync(
            "kyc.decide",
            new AuditDetails(
                new JsonObject
                {
                    ["status"] = status,
                    ["idSighted"] = sighted,
                    ["approvedLimit"] = limit,
                    ["approvedRoleId"] = role?.ToString(),
                }
            )
            {
                Entity = "kyc_case",
                EntityId = id,
            },
            ct
        );
    }
}
