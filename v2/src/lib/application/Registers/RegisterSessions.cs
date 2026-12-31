using Npgsql;
using Shopper.Application.Access;
using Shopper.Domain;
using Shopper.Domain.Access;
using Shopper.Domain.Audit;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Registers;

/// <summary>For what a signed-in cashier does online: the session must be live and the role must hold the permission now.</summary>
public static class RegisterSessions
{
    /// <param name="permission">Null when a live session is enough, as for reading back the cashier's own request.</param>
    public static async Task<CommandContext> RequireAsync(
        NpgsqlDataSource source,
        RegisterScope register,
        string proof,
        string? permission,
        string appVersion,
        CancellationToken ct,
        bool originalOnly = false
    )
    {
        await using var db = await source.OpenConnectionAsync(ct);
        var who = await db.FirstAsync(
            $"""
            SELECT user_id, role_name FROM cashier_session WHERE org_id = {register.OrgId} AND device_id = {register.DeviceId}
              AND branch_id = {register.BranchId} AND token_hash = {CanonicalJson.Sha256(proof)}
              AND (NOT {originalOnly} OR parent_session_id IS NULL)
              AND revoked_at IS NULL AND issued_at <= now() AND expires_at > now()
              AND (parent_session_id IS NULL OR (({permission is null} OR ({permission
                is Permissions.Sell
                    or Permissions.RequestRefund
                    or Permissions.TakeMomo} AND permissions ? {permission}))
                  AND EXISTS (SELECT 1 FROM cashier_session parent WHERE parent.org_id={register.OrgId}
                    AND parent.id=cashier_session.parent_session_id AND parent.revoked_at IS NULL)))
            """,
            r => (UserId: r.GetGuid(0), Role: r.GetString(1)),
            ct
        );
        if (who.UserId == Guid.Empty)
            throw new RuleException("INVALID_SESSION", "Your sign-in has ended. Sign in again.");
        var allowed =
            permission is null
            || await Grants.HoldsAsync(db, register.OrgId, who.UserId, permission, register.BranchId, DateTimeOffset.UtcNow, ct);
        return allowed
            ? register.Context(appVersion) with
            {
                ActorId = who.UserId,
                Role = who.Role,
            }
            : throw new RuleException("FORBIDDEN", "Your role does not allow this. Ask a manager.");
    }
}
