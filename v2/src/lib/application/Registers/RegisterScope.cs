using Npgsql;
using Shopper.Domain.Audit;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Registers;

/// <summary>An enrolled register and where it stands, proven by its token. Requests never name their own shop.</summary>
public sealed record RegisterScope(Guid OrgId, Guid DeviceId, Guid BranchId, Guid StoreId)
{
    public CommandContext Context(string appVersion) => new(OrgId, appVersion) { DeviceId = DeviceId, BranchId = BranchId };

    public static Task<RegisterScope?> ResolveAsync(NpgsqlConnection db, Guid deviceId, string token, CancellationToken ct) =>
        db.FirstAsync(
            $"""
            SELECT d.org_id, d.id, d.branch_id, b.store_id FROM device_credential c
            JOIN device d ON d.org_id = c.org_id AND d.id = c.device_id
            JOIN branch b ON b.org_id = d.org_id AND b.id = d.branch_id
            WHERE d.id = {deviceId} AND c.token_hash = {CanonicalJson.Sha256(token)} AND c.revoked_at IS NULL
            """,
            r => new RegisterScope(r.GetGuid(0), r.GetGuid(1), r.GetGuid(2), r.GetGuid(3)),
            ct
        );
}
