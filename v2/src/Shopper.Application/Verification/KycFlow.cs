using Shopper.Application.Workflows;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Verification;

public sealed class KycFlow(CommandRunner commands) : CaseFlow(commands, "kyc")
{
    protected override Task<string?> KeyAsync(CommandScope scope, Guid id, CancellationToken ct) =>
        scope.Db.FirstAsync($"SELECT id FROM kyc_case WHERE org_id={scope.OrgId} AND id={id}", r => r.GetGuid(0).ToString(), ct);

    protected override async Task<CaseWait> AdvanceAsync(CommandScope scope, Guid id, string key, CancellationToken ct)
    {
        var row = await scope.Db.FirstAsync(
            $"""
            SELECT status,CASE WHEN status='otp_sent' THEN otp_expires_at ELSE decision_due_at END
            FROM kyc_case WHERE org_id={scope.OrgId} AND id={id}
            """,
            r => (Status: r.GetString(0), Due: r.Maybe<DateTimeOffset>(1)),
            ct
        );
        if (row.Status is not ("otp_sent" or "id_needed" or "review"))
            return await EndAsync(scope, id, key, row.Status ?? "removed", "kyc.close", ct);
        if (row.Due is null || row.Due > DateTimeOffset.UtcNow)
            return new CaseWait(row.Due);
        await scope.Db.ExecuteAsync(
            $"""
            UPDATE kyc_case SET status='expired',updated_at=now(),otp_digest=NULL
            WHERE org_id={scope.OrgId} AND id={id} AND status={row.Status}
            """,
            ct
        );
        return await EndAsync(scope, id, key, "expired", "kyc.expire", ct);
    }
}
