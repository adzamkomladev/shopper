using Shopper.Application.Workflows;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Verification;

public sealed class TradingFlow(CommandRunner commands) : CaseFlow(commands, Name)
{
    public const string Name = "onboarding";

    protected override Task<string?> KeyAsync(CommandScope scope, Guid id, CancellationToken ct) =>
        scope.Db.FirstAsync(
            $"SELECT org_id FROM onboarding WHERE org_id={scope.OrgId} AND org_id={id}",
            r => $"onboarding-{r.GetGuid(0)}",
            ct
        );

    internal static async Task SaleAsync(CommandScope scope, CancellationToken ct)
    {
        var key = $"onboarding-{scope.OrgId}";
        if (await scope.OwnedAsync(key, Name, ct) == "waiting")
            scope.Stage(new CaseMoved(scope.OrgId, Name, scope.OrgId, key, true));
    }

    protected override async Task<CaseWait> AdvanceAsync(CommandScope scope, Guid id, string key, CancellationToken ct)
    {
        var row = await scope.Db.FirstAsync(
            $"""
            SELECT created_at + interval '30 days', (SELECT min(occurred_at) FROM sale WHERE org_id={scope.OrgId})
            FROM onboarding WHERE org_id={scope.OrgId}
            """,
            r => (Deadline: r.Time(0), First: r.Maybe<DateTimeOffset>(1)),
            ct
        );
        if (row.First is null)
            return row.Deadline > DateTimeOffset.UtcNow
                ? new CaseWait(row.Deadline)
                : await EndAsync(scope, id, key, "closed", "onboarding.close", ct);
        await scope.Db.ExecuteAsync(
            $"""
            UPDATE onboarding SET first_sale_at={row.First},status='trading',updated_at=now() WHERE org_id={scope.OrgId}
            """,
            ct
        );
        return await EndAsync(scope, id, key, "trading", "onboarding.trading", ct);
    }
}
