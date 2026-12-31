using System.Text.Json.Nodes;
using Npgsql;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Access;

/// <summary>Signs a person in to the back office with their email and password.</summary>
public sealed class WebSignIn(CommandRunner commands, NpgsqlDataSource source, string appVersion)
{
    public async Task<(Identity? Who, SignInRefusal? Refused)> SignInAsync(
        string email,
        string password,
        CancellationToken ct,
        string? shopCode = null
    )
    {
        var orgId = await ShopAsync(shopCode, ct);
        if (orgId == Guid.Empty)
            return (
                null,
                new SignInRefusal(
                    string.IsNullOrWhiteSpace(shopCode)
                        ? "This server has no shop yet."
                        : "That email and password do not match.",
                    401
                )
            );
        var (userId, matches) = await Identities.MatchesAsync(source, orgId, email.Trim(), password, ct);
        return await commands.RunAsync<(Identity?, SignInRefusal?)>(
            "user.login",
            new CommandContext(orgId, appVersion),
            async scope =>
            {
                var (who, refused) = await Identities.ByPasswordAsync(scope, userId, matches, ct);
                scope.Context = scope.Context with { ActorId = who?.UserId, Role = who?.RoleName };
                var payload = new JsonObject
                {
                    ["userId"] = userId == Guid.Empty ? null : userId.ToString(),
                    ["success"] = who is not null,
                };
                return new Outcome<(Identity?, SignInRefusal?)>((who, refused), new AuditDetails(payload));
            },
            ct
        );
    }

    /// <summary>Who this is now: a role change or a deactivation counts from the next request, not the next sign-in.</summary>
    public async Task<(Identity Who, HashSet<string> Permissions, Guid[] Branches)?> CurrentAsync(
        Guid orgId,
        Guid userId,
        CancellationToken ct
    )
    {
        await using var db = await source.OpenConnectionAsync(ct);
        var who = await db.FirstAsync(
            $"""
            SELECT u.name, r.id, r.name FROM member m
            JOIN "user" u ON u.org_id = m.org_id AND u.id = m.user_id
            JOIN role r ON r.org_id = m.org_id AND r.id = m.role_id
            WHERE m.org_id = {orgId} AND m.user_id = {userId} AND m.deactivated_at IS NULL
            """,
            r => new Identity(orgId, userId, r.GetString(0), r.GetGuid(1), r.GetString(2)),
            ct
        );
        if (who is null)
            return null;
        return (
            who,
            [.. await Grants.OfRoleAsync(db, orgId, who.RoleId, tillOnly: false, ct)],
            [.. await Grants.BranchesAsync(db, orgId, userId, ct)]
        );
    }

    /// <summary>A local box has a default shop. A hosted sign-in can select a shop by its public code.</summary>
    private async Task<Guid> ShopAsync(string? code, CancellationToken ct)
    {
        await using var db = await source.OpenConnectionAsync(ct);
        if (!string.IsNullOrWhiteSpace(code))
            return await db.FirstAsync($"SELECT id FROM org WHERE slug={code.Trim().ToLowerInvariant()}", r => r.GetGuid(0), ct);
        return await db.FirstAsync($"SELECT id FROM org ORDER BY id LIMIT 1", r => r.GetGuid(0), ct);
    }
}
