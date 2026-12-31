using System.Text.Json.Nodes;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Reports;

public sealed class DailyAnchor(CommandRunner commands)
{
    public static string Key(Guid org, DateOnly day) => $"anchor-{org}-{day:yyyy-MM-dd}";

    internal static async Task<bool> QueueAsync(CommandScope scope, DateOnly day, CancellationToken ct)
    {
        var key = Key(scope.OrgId, day);
        if (
            await scope.Db.FirstAsync(
                $"SELECT true FROM workflow_run WHERE org_id={scope.OrgId} AND instance_id={key}",
                r => r.GetBoolean(0),
                ct
            )
        )
            return false;
        await scope.ClaimAsync(key, "audit-anchor", ct);
        scope.Stage(new DayScheduled(scope.OrgId, null, day));
        return true;
    }

    public Task RecordAsync(CommandContext context, DateOnly day, CancellationToken ct) =>
        commands.RunStepAsync(
            "audit.anchor",
            context,
            new Checkpoint(Key(context.OrgId, day), "audit-anchor", "anchor", "completed"),
            async scope =>
            {
                var count = await scope.Db.ExecuteAsync(
                    $"""
                    INSERT INTO audit_anchor(org_id,day,stream,chain_seq,hash)
                    SELECT {scope.OrgId},{day},heads.* FROM (
                      (SELECT 'org' AS stream,chain_seq,hash FROM audit_log WHERE org_id={scope.OrgId}
                        AND chain_seq IS NOT NULL ORDER BY chain_seq DESC LIMIT 1)
                      UNION ALL
                      (SELECT DISTINCT ON (stream_id) stream_id::text,chain_seq,hash FROM device_audit
                        WHERE org_id={scope.OrgId} ORDER BY stream_id,chain_seq DESC)
                    ) heads ON CONFLICT DO NOTHING
                    """,
                    ct
                );
                var output = new JsonObject { ["day"] = day.ToString("yyyy-MM-dd"), ["streams"] = count };
                return new Outcome<JsonObject>(output, new AuditDetails(output) { Entity = "audit_anchor" });
            },
            ct
        );
}
