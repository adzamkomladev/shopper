using Shopper.Application.Workflows;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Verification;

public sealed class RegistrationLinkFlow(CommandRunner commands) : CaseFlow(commands, "auth.registration", registration: true)
{
    protected override Task<string?> KeyAsync(CommandScope scope, Guid id, CancellationToken ct) =>
        scope.Db.FirstAsync(
            $"SELECT id FROM registration_request WHERE org_id={scope.OrgId} AND id={id}",
            r => r.GetGuid(0).ToString(),
            ct
        );

    protected override async Task<CaseWait> AdvanceAsync(CommandScope scope, Guid id, string key, CancellationToken ct)
    {
        var row = await scope.Db.FirstAsync(
            $"""
            SELECT verified_at IS NOT NULL OR completed_at IS NOT NULL, expires_at
            FROM registration_request WHERE org_id={scope.OrgId} AND id={id}
            """,
            r => (Verified: r.GetBoolean(0), Due: r.Time(1)),
            ct
        );
        if (!row.Verified && row.Due > DateTimeOffset.UtcNow)
            return new CaseWait(row.Due);
        return await EndAsync(scope, id, key, row.Verified ? "verified" : "expired", "auth.registration.end", ct);
    }
}
