using System.Text.Json.Nodes;
using Npgsql;
using Shopper.Application.Setup;
using Shopper.Domain;
using Shopper.Domain.Access;
using Shopper.Domain.Audit;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Verification;

public sealed record Invite(Guid Org, string Shop, string Email, Guid RoleId, string Role);

public sealed class Invitations(NpgsqlDataSource source, CommandRunner commands)
{
    public async Task<Invite?> PreviewAsync(Guid id, string? token, CancellationToken ct)
    {
        await using var db = await source.OpenConnectionAsync(ct);
        return await ReadAsync(db, id, token, ct);
    }

    public async Task<bool> AcceptAsync(
        Guid id,
        string? token,
        string? name,
        string? password,
        string version,
        CancellationToken ct
    )
    {
        if (await PreviewAsync(id, token, ct) is not { } start)
            return false;
        if (name?.Trim() is not { Length: > 0 and <= 120 } fullName || password is not { Length: >= 12 and <= 128 })
            throw new RuleException("MALFORMED", "Enter your name and a password of 12 to 128 characters.");
        var hash = PasswordHash.Create(password);
        return await commands.RunAsync(
            "auth.invitation.accept",
            new CommandContext(start.Org, version),
            async scope =>
            {
                if (await ReadAsync(scope.Db, id, token, ct) is not { } row || row != start)
                    return new Outcome<bool>(false, null);
                if (
                    await scope.Db.FirstAsync(
                        $"""
                        SELECT true FROM "user" WHERE org_id={scope.OrgId} AND lower(email)={row.Email}
                        """,
                        r => r.GetBoolean(0),
                        ct
                    )
                )
                    throw new RuleException("CONFLICT", "You already have an account. Sign in with your password.");
                var user = await Provision.MemberAsync(scope, fullName, row.Email, row.RoleId, hash, ct);
                await scope.Db.ExecuteAsync(
                    $"""
                    UPDATE invitation SET status='accepted',consumed_at=now(),updated_at=now(),token_digest=NULL
                    WHERE org_id={scope.OrgId} AND id={id}
                    """,
                    ct
                );
                await WakeAsync(scope, id, ct);
                var detail = new JsonObject
                {
                    ["invitationId"] = id.ToString(),
                    ["userId"] = user.ToString(),
                    ["roleId"] = row.RoleId.ToString(),
                };
                return new Outcome<bool>(true, new AuditDetails(detail) { Entity = "member", EntityId = user });
            },
            ct
        );
    }

    internal static async Task WakeAsync(CommandScope scope, Guid id, CancellationToken ct)
    {
        if (await scope.OwnedAsync(id.ToString(), "auth.invitation", ct) == "waiting")
            scope.Stage(new CaseMoved(scope.OrgId, "auth.invitation", id, id.ToString(), true));
    }

    private static Task<Invite?> ReadAsync(NpgsqlConnection db, Guid id, string? token, CancellationToken ct) =>
        db.FirstAsync(
            $"""
            SELECT o.id,o.name,i.email,r.id,r.name FROM invitation i JOIN org o ON o.id=i.org_id
              JOIN role r ON r.org_id=i.org_id AND r.id=i.role_id AND NOT r.protected_owner AND r.archived_at IS NULL
            WHERE i.id={id} AND i.status='pending' AND i.expires_at>now() AND i.token_digest={CanonicalJson.Sha256(token ?? "")}
            """,
            r => new Invite(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetGuid(3), r.GetString(4)),
            ct
        );
}
