using Npgsql;
using Shopper.Application.Access;
using Shopper.Domain;
using Shopper.Domain.Audit;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Registers;

/// <summary>For what a signed-in cashier does online: the session must be live and the role must hold the permission now.</summary>
public static class RegisterSessions
{
    public static async Task<CommandContext> RequireAsync(
        NpgsqlDataSource source,
        RegisterScope register,
        string proof,
        string permission,
        string appVersion,
        CancellationToken ct
    )
    {
        await using var db = await source.OpenConnectionAsync(ct);
        var who = await db.FirstAsync(
            $"""
            SELECT user_id, role_name FROM cashier_session WHERE org_id = {register.OrgId} AND device_id = {register.DeviceId}
              AND branch_id = {register.BranchId} AND token_hash = {CanonicalJson.Sha256(proof)}
              AND revoked_at IS NULL AND expires_at > now()
            """,
            r => (UserId: r.GetGuid(0), Role: r.GetString(1)),
            ct
        );
        if (who.UserId == Guid.Empty)
            throw new RuleException("INVALID_SESSION", "Your sign-in has ended. Sign in again.");
        var allowed = await Grants.HoldsAsync(
            db,
            register.OrgId,
            who.UserId,
            permission,
            register.BranchId,
            DateTimeOffset.UtcNow,
            ct
        );
        return allowed
            ? register.Context(appVersion) with
            {
                ActorId = who.UserId,
                Role = who.Role,
            }
            : throw new RuleException("FORBIDDEN", "Your role does not allow this. Ask a manager.");
    }
}
