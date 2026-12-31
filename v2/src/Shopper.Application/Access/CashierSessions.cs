using Npgsql;
using Shopper.Application.Registers;
using Shopper.Domain;
using Shopper.Domain.Audit;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Access;

public sealed record CashierSession(
    Guid UserId,
    DateTimeOffset IssuedAt,
    DateTimeOffset ExpiresAt,
    string[] Permissions,
    string RoleName
)
{
    public bool Allows(string permission, DateTimeOffset at) =>
        at >= IssuedAt && at < ExpiresAt && Permissions.Contains(permission);
}

/// <summary>The one check that a request from a register is made by the person signed in there.</summary>
public static class CashierSessions
{
    /// <summary>Found only while the register's credential, its place and the membership also hold.</summary>
    public static Task<CashierSession?> FindAsync(
        NpgsqlConnection db,
        RegisterScope register,
        Guid sessionId,
        string proof,
        CancellationToken ct
    ) =>
        db.FirstAsync(
            $"""
            SELECT s.user_id, s.issued_at,
              least(s.expires_at, m.deactivated_at,
                (SELECT max(mb.created_at) FROM member_branch mb WHERE mb.org_id=m.org_id AND mb.member_id=m.id
                  HAVING NOT bool_or(mb.branch_id=s.branch_id))),
              ARRAY(SELECT jsonb_array_elements_text(s.permissions)), s.role_name
            FROM cashier_session s
            JOIN device_credential c ON c.org_id = s.org_id AND c.device_id = s.device_id AND c.revoked_at IS NULL
            JOIN device d ON d.org_id = s.org_id AND d.id = s.device_id
            JOIN branch b ON b.org_id = d.org_id AND b.id = d.branch_id
            JOIN member m ON m.org_id = s.org_id AND m.user_id = s.user_id
            WHERE s.org_id = {register.OrgId} AND s.id = {sessionId} AND s.device_id = {register.DeviceId}
              AND s.branch_id = {register.BranchId} AND s.token_hash = {CanonicalJson.Sha256(proof)}
              AND (s.parent_session_id IS NULL OR EXISTS (SELECT 1 FROM cashier_session parent
                  WHERE parent.org_id=s.org_id AND parent.id=s.parent_session_id AND parent.revoked_at IS NULL))
              AND s.revoked_at IS NULL AND d.branch_id = {register.BranchId} AND b.store_id = {register.StoreId}
            """,
            r => new CashierSession(r.GetGuid(0), r.Time(1), r.Time(2), r.GetFieldValue<string[]>(3), r.GetString(4)),
            ct
        );

    /// <summary>
    /// Requires a session that allows <paramref name="permission"/> and makes its cashier the actor. Without
    /// <paramref name="occurredAt"/> it is judged now; a document made offline is judged at the time it was made, and a
    /// till clock behind the sign-in reads as the sign-in itself.
    /// </summary>
    public static async Task<CashierSession> RequireAsync(
        CommandScope scope,
        RegisterScope register,
        (Guid OrgId, Guid SessionId) claimed,
        string proof,
        string permission,
        DateTimeOffset? occurredAt,
        CancellationToken ct
    )
    {
        var session = await RequireAsync(scope.Db, register, claimed, proof, permission, occurredAt, ct);
        scope.Context = scope.Context with { ActorId = session.UserId, Role = session.RoleName };
        return session;
    }

    /// <summary>The same check for a read, which has no actor to record.</summary>
    public static async Task<CashierSession> RequireAsync(
        NpgsqlConnection db,
        RegisterScope register,
        (Guid OrgId, Guid SessionId) claimed,
        string proof,
        string permission,
        DateTimeOffset? occurredAt,
        CancellationToken ct
    )
    {
        if (claimed.OrgId != register.OrgId)
            throw new RuleException("SCOPE", "This request belongs to another shop.");
        var session = await FindAsync(db, register, claimed.SessionId, proof, ct)
            ?? throw new RuleException("INVALID_SESSION", "The cashier is not signed in on this register.");
        var at = occurredAt is { } then ? (then > session.IssuedAt ? then : session.IssuedAt) : DateTimeOffset.UtcNow;
        if (at < session.IssuedAt || at >= session.ExpiresAt)
            throw new RuleException("INVALID_SESSION", "The cashier was not signed in on this register at that time.");
        if (!session.Allows(permission, at))
            throw new RuleException("PERMISSION_DENIED", "This cashier may not do that.");
        return session;
    }
}
