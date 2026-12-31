using System.Net.Mail;
using Shopper.Application.Verification;
using Shopper.Contracts;
using Shopper.Domain;
using Shopper.Domain.Audit;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Management;

internal sealed partial record Desk
{
    private Task<List<DeskOption>> AssignableAsync(CancellationToken ct) =>
        Db.QueryAsync(
            $"""
            SELECT r.id,r.name FROM role r WHERE r.org_id={Org} AND r.archived_at IS NULL AND NOT r.protected_owner
              AND NOT EXISTS (SELECT FROM role_permission rp JOIN permission p ON p.org_id=rp.org_id AND p.id=rp.permission_id
                WHERE rp.org_id=r.org_id AND rp.role_id=r.id AND NOT (p.code=ANY({Permissions.ToArray()})))
            ORDER BY r.name
            """,
            r => new DeskOption(r.GetGuid(0).ToString(), r.GetString(1)),
            ct
        );

    private async Task AddColleagueAsync(CommandScope scope, DeskEdit edit, CancellationToken ct)
    {
        var email = edit.Values["email"].ToLowerInvariant();
        if (email.Length > 254 || !MailAddress.TryCreate(email, out var address) || address.Address != email)
            throw new RuleException("MALFORMED", "Enter a valid email address.");
        if (
            await Db.FirstAsync(
                $"""
                SELECT EXISTS(SELECT FROM invitation WHERE org_id={Org} AND email={email} AND status='pending' AND expires_at>now())
                    OR EXISTS(SELECT FROM "user" WHERE org_id={Org} AND lower(email)={email})
                """,
                r => r.GetBoolean(0),
                ct
            )
        )
            throw new RuleException("CONFLICT", "This person is already invited or on staff.");
        if (edit.Action == "create")
        {
            var name = edit.Values["name"];
            if (name.Length > 100 || name.Any(char.IsControl))
                throw new RuleException("MALFORMED", "Enter the colleague’s name in up to 100 characters.");
            var credentials = Setup.Standalone.Credentials(edit.Values["password"], edit.Values["pin"]);
            var user = await Setup.Provision.MemberAsync(
                scope,
                name,
                email,
                Guid.Parse(edit.Values["role"]),
                credentials.Password,
                ct
            );
            await Db.ExecuteAsync($"INSERT INTO cashier_pin(org_id,user_id,pin_hash) VALUES({Org},{user},{credentials.Pin})", ct);
            return;
        }
        var id = edit.RequestId;
        var digest = CanonicalJson.Sha256(Site.Token("invitation", id));
        await Db.ExecuteAsync(
            $"""
            INSERT INTO invitation(id,org_id,organization_id,email,role_id,inviter_id,expires_at,token_digest)
            VALUES({id},{Org},{Org},{email},{Guid.Parse(edit.Values["role"])},{Actor},now()+interval '7 days',{digest})
            """,
            ct
        );
        if (!await scope.ClaimAsync(id.ToString(), "auth.invitation", ct))
            throw Conflict();
        scope.Stage(new CaseMoved(Org, "auth.invitation", id, id.ToString(), false));
        scope.Stage(new VerificationRequested(Org, id));
    }

    private async Task<Section> InvitationsAsync(CancellationToken ct)
    {
        var roles = await AssignableAsync(ct);
        var rows = await Db.QueryAsync(
            $"""
            SELECT i.id,i.email,i.status,i.expires_at,r.id,r.name,i.xmin::text FROM invitation i
            JOIN role r ON r.org_id=i.org_id AND r.id=i.role_id
            WHERE i.org_id={Org} AND i.email ILIKE {Pattern} AND ({Target}::text IS NULL OR i.id::text={Target})
            ORDER BY i.created_at DESC,i.id LIMIT {Limit} OFFSET {Offset}
            """,
            r => new DeskRow(
                r.GetGuid(0).ToString(),
                r.GetString(1),
                $"{r.GetString(5)} · Expires {r.Time(3):dd MMM yyyy}",
                r.GetString(2),
                r.GetString(6),
                r.GetString(2) == "pending"
                && May("role.write")
                && May("user.write")
                && roles.Any(x => x.Value == r.GetGuid(4).ToString())
                    ? [new("cancel", "Cancel invitation", [], true)]
                    : []
            ),
            ct
        );
        return new("Send new invitations from Staff. Cancel an unused link before inviting the same address again.", [], rows);
    }

    private async Task CancelInvitationAsync(CommandScope scope, DeskEdit edit, CancellationToken ct)
    {
        var id = Guid.Parse(edit.Id);
        await Db.ExecuteAsync(
            $"""
            UPDATE invitation SET status='cancelled',token_digest=NULL,updated_at=now()
            WHERE org_id={Org} AND id={id} AND status='pending'
            """,
            ct
        );
        await Invitations.WakeAsync(scope, id, ct);
    }
}
