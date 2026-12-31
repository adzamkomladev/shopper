using Shopper.Application.Workflows;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Verification;

public sealed class InvitationFlow(CommandRunner commands) : CaseFlow(commands, "auth.invitation")
{
    protected override Task<string?> KeyAsync(CommandScope scope, Guid id, CancellationToken ct) =>
        scope.Db.FirstAsync(
            $"SELECT id FROM invitation WHERE org_id={scope.OrgId} AND id={id}",
            r => r.GetGuid(0).ToString(),
            ct
        );

    protected override async Task<CaseWait> AdvanceAsync(CommandScope scope, Guid id, string key, CancellationToken ct)
    {
        var row = await scope.Db.FirstAsync(
            $"SELECT status,expires_at FROM invitation WHERE org_id={scope.OrgId} AND id={id}",
            r => (Status: r.GetString(0), Expires: r.Time(1)),
            ct
        );
        if (row.Status != "pending")
            return await EndAsync(scope, id, key, row.Status ?? "removed", "auth.invitation.end", ct);
        if (row.Expires > DateTimeOffset.UtcNow)
            return new CaseWait(row.Expires);
        await scope.Db.ExecuteAsync(
            $"""
            UPDATE invitation SET status='expired',updated_at=now() WHERE org_id={scope.OrgId} AND id={id} AND status='pending'
            """,
            ct
        );
        await scope.AuditAsync("auth.invitation.expire", About(id, key, "expired"), ct);
        return await EndAsync(scope, id, key, "expired", "auth.invitation.end", ct);
    }
}
