using Shopper.Application.Workflows;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Verification;

/// <summary>The signup owns its audit trail until the organization exists. A box runs independently after provisioning.</summary>
public sealed class SignupFlow(CommandRunner commands) : CaseFlow(commands, "onboarding.registration", registration: true)
{
    protected override Task<string?> KeyAsync(CommandScope scope, Guid id, CancellationToken ct) =>
        scope.Db.FirstAsync(
            $"SELECT id FROM registration_request WHERE org_id={scope.OrgId} AND id={id}",
            r => $"onboarding-{r.GetGuid(0)}",
            ct
        );

    protected override async Task<CaseWait> AdvanceAsync(CommandScope scope, Guid id, string key, CancellationToken ct)
    {
        var row = await scope.Db.FirstAsync(
            $"""
            SELECT completed_at IS NOT NULL,expires_at,offer FROM registration_request WHERE org_id={scope.OrgId} AND id={id}
            """,
            r => (Complete: r.GetBoolean(0), Expires: r.Time(1), Offer: r.GetString(2)),
            ct
        );
        if (!row.Complete)
            return row.Expires > DateTimeOffset.UtcNow
                ? new CaseWait(row.Expires)
                : await EndAsync(scope, id, key, "abandoned", "onboarding.registration.abandon", ct);
        await EndAsync(scope, id, key, "provisioned", "onboarding.registration.provisioned", ct);
        if (row.Offer == "box")
            return CaseWait.Done;
        scope.Registration = false;
        if (await scope.ClaimAsync(key, TradingFlow.Name, ct))
        {
            await scope.AuditAsync("onboarding.start", About(id, key, "setup"), ct);
            scope.Stage(new CaseMoved(scope.OrgId, TradingFlow.Name, id, key, false));
        }
        return CaseWait.Done;
    }
}
