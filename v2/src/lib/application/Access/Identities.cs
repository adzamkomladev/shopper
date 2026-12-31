using Npgsql;
using Shopper.Domain.Access;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Access;

public sealed record Identity(Guid OrgId, Guid UserId, string Name, Guid RoleId, string RoleName);

/// <summary>Why a sign-in was refused. It is returned, not thrown, so the failure count commits.</summary>
public sealed record SignInRefusal(string Message, int Status, DateTimeOffset? LockedUntil = null);

/// <summary>Checks a PIN or a password. Five wrong tries lock that one credential for 15 minutes.</summary>
public static class Identities
{
    private const int Tries = 5;
    private static readonly TimeSpan Lockout = TimeSpan.FromMinutes(15);

    private sealed record Credential(Guid UserId, string? Hash, int Attempts, DateTimeOffset? LockedUntil);

    /// <summary>The slow hash runs before any lock is taken: signing in must not hold up a sale.</summary>
    public static async Task<bool> MatchesAsync(
        NpgsqlDataSource source,
        Guid orgId,
        Guid userId,
        string pin,
        CancellationToken ct
    )
    {
        await using var db = await source.OpenConnectionAsync(ct);
        var hash = await db.FirstAsync(
            $"SELECT pin_hash FROM cashier_pin WHERE org_id = {orgId} AND user_id = {userId}",
            r => r.GetString(0),
            ct
        );
        return PasswordHash.Verify(hash ?? PasswordHash.Decoy, pin) && hash is not null;
    }

    public static async Task<(Guid UserId, bool Matches)> MatchesAsync(
        NpgsqlDataSource source,
        Guid orgId,
        string email,
        string password,
        CancellationToken ct
    )
    {
        await using var db = await source.OpenConnectionAsync(ct);
        var found = await db.FirstAsync(
            $"""
            SELECT u.id, a.password FROM "user" u
            LEFT JOIN account a ON a.org_id = u.org_id AND a.user_id = u.id AND a.provider_id = 'credential'
            WHERE u.org_id = {orgId} AND lower(u.email) = lower({email})
            """,
            r => (Id: r.GetGuid(0), Hash: r.Text(1)),
            ct
        );
        return (found.Id, PasswordHash.Verify(found.Hash ?? PasswordHash.Decoy, password) && found.Hash is not null);
    }

    public static async Task<(Identity? Who, SignInRefusal? Refused)> ByPinAsync(
        CommandScope scope,
        Guid userId,
        bool matches,
        CancellationToken ct
    )
    {
        var record = await scope.Db.FirstAsync(
            $"SELECT user_id, attempts, locked_until FROM cashier_pin WHERE org_id = {scope.OrgId} AND user_id = {userId} FOR UPDATE",
            r => new Credential(r.GetGuid(0), null, r.GetInt32(1), r.Maybe<DateTimeOffset>(2)),
            ct
        );
        const string wrong = "That PIN is not right.";
        if (record is null)
            return (null, new SignInRefusal(wrong, 401));
        var (attempts, lockedUntil, refused) = Count(record, matches, wrong, "This PIN is locked after too many tries.");
        await scope.Db.ExecuteAsync(
            $"UPDATE cashier_pin SET attempts = {attempts}, locked_until = {lockedUntil} WHERE org_id = {scope.OrgId} AND user_id = {userId}",
            ct
        );
        return refused is null ? await MemberAsync(scope, userId, ct) : (null, refused);
    }

    public static async Task<(Identity? Who, SignInRefusal? Refused)> ByPasswordAsync(
        CommandScope scope,
        Guid userId,
        bool matches,
        CancellationToken ct
    )
    {
        var record = await scope.Db.FirstAsync(
            $"""SELECT id, password_attempts, password_locked_until FROM "user" WHERE org_id = {scope.OrgId} AND id = {userId} FOR UPDATE""",
            r => new Credential(r.GetGuid(0), null, r.GetInt32(1), r.Maybe<DateTimeOffset>(2)),
            ct
        );
        const string wrong = "That email and password do not match.";
        if (record is null)
            return (null, new SignInRefusal(wrong, 401));
        var (attempts, lockedUntil, refused) = Count(record, matches, wrong, "Sign-in is locked after too many tries.");
        await scope.Db.ExecuteAsync(
            $"""UPDATE "user" SET password_attempts = {attempts}, password_locked_until = {lockedUntil}, updated_at = now() WHERE org_id = {scope.OrgId} AND id = {userId}""",
            ct
        );
        return refused is null ? await MemberAsync(scope, userId, ct) : (null, refused);
    }

    private static (int Attempts, DateTimeOffset? LockedUntil, SignInRefusal? Refused) Count(
        Credential record,
        bool matches,
        string wrong,
        string locked
    )
    {
        var now = DateTimeOffset.UtcNow;
        if (record.LockedUntil > now)
            return (record.Attempts, record.LockedUntil, new SignInRefusal(locked, 429, record.LockedUntil));
        if (matches)
            return (0, null, null);
        // An expired lock starts a fresh count.
        var attempts = (record.LockedUntil is null ? record.Attempts : 0) + 1;
        DateTimeOffset? until = attempts >= Tries ? now + Lockout : null;
        return (attempts, until, until is null ? new SignInRefusal(wrong, 401) : new SignInRefusal(locked, 429, until));
    }

    private static async Task<(Identity?, SignInRefusal?)> MemberAsync(CommandScope scope, Guid userId, CancellationToken ct)
    {
        var member = await scope.Db.FirstAsync(
            $"""
            SELECT u.name, r.id, r.name, m.deactivated_at IS NOT NULL FROM member m
            JOIN role r ON r.org_id = m.org_id AND r.id = m.role_id
            JOIN "user" u ON u.org_id = m.org_id AND u.id = m.user_id
            WHERE m.org_id = {scope.OrgId} AND m.user_id = {userId}
            """,
            r => (Who: new Identity(scope.OrgId, userId, r.GetString(0), r.GetGuid(1), r.GetString(2)), Left: r.GetBoolean(3)),
            ct
        );
        return member switch
        {
            { Who: null } => (null, new SignInRefusal("This person is not a member of the shop.", 401)),
            { Left: true } => (null, new SignInRefusal("This account is deactivated. Ask a manager.", 403)),
            _ => (member.Who, null),
        };
    }
}
