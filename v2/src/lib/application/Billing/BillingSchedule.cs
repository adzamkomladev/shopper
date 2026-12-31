using System.Text.Json.Nodes;
using Npgsql;
using Shopper.Domain;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Billing;

/// <summary>Start missing terms on upgrade. Thereafter each invoice or renewal schedules its successor in its own transaction.</summary>
public static class BillingSchedule
{
    public static async Task ResumeAsync(
        NpgsqlDataSource source,
        CommandRunner commands,
        string version,
        CancellationToken ct,
        BillingCheckout checkout
    )
    {
        if (!commands.Hosted)
            return;
        await using var db = await source.OpenConnectionAsync(ct);
        var shops = await db.QueryAsync(
            $"""
            WITH due AS (
                SELECT org_id,concat('billing-',org_id,'-',next_invoice_on) AS key FROM subscription
                UNION ALL
                SELECT org_id,concat('renewal-',licence_id,'-',licence->>'maintenanceUntil')
                FROM licence_purchase WHERE {checkout.Renewals} AND status='paid' AND licence_id IS NOT NULL
            )
            SELECT DISTINCT d.org_id FROM due d
            WHERE NOT EXISTS(SELECT FROM workflow_run WHERE org_id=d.org_id AND instance_id=d.key)
              AND NOT EXISTS(SELECT FROM box_move WHERE org_id=d.org_id AND status IN ('open','claimed','archived'))
              AND NOT EXISTS(SELECT FROM cloud_move WHERE org_id=d.org_id AND status<>'failed')
            """,
            r => r.GetGuid(0),
            ct
        );
        await db.CloseAsync();
        foreach (var org in shops)
        {
            try
            {
                await commands.RunAsync(
                    "billing.resume",
                    new(org, version),
                    async scope =>
                    {
                        await StartAsync(scope, ct, checkout.Renewals);
                        return new Outcome<bool>(true, null);
                    },
                    ct
                );
            }
            catch (RuleException transfer) when (transfer.Code == "MOVING")
            {
                // A transfer started after the startup scan but before the shop lock.
            }
        }
    }

    public static async Task StartAsync(CommandScope scope, CancellationToken ct, bool renewals = false)
    {
        if (!scope.Hosted)
            return;
        var due = await scope.Db.QueryAsync(
            $"""
            SELECT 'billing',id, next_invoice_on::text FROM subscription WHERE org_id={scope.OrgId}
            UNION ALL
            SELECT 'renewal',licence_id,licence->>'maintenanceUntil' FROM licence_purchase p
            WHERE {renewals} AND org_id={scope.OrgId} AND status='paid' AND licence_id IS NOT NULL
              AND licence->>'maintenanceUntil' IS NOT NULL
              AND NOT EXISTS(SELECT FROM licence_revocation WHERE org_id=p.org_id AND licence_id=p.licence_id)
            """,
            r => (Kind: r.GetString(0), Id: r.GetGuid(1), Day: r.GetString(2)),
            ct
        );
        foreach (var (kind, id, day) in due)
        {
            var key = kind == "billing" ? $"billing-{scope.OrgId}-{day}" : $"renewal-{id}-{day}";
            try
            {
                if (!await scope.ClaimAsync(key, kind, ct))
                    continue;
            }
            catch (RuleException owner) when (owner.Code == "workflow_exists")
            {
                // A v1 run, including a completed one, stays with its original owner.
                continue;
            }
            scope.Stage(new CaseMoved(scope.OrgId, kind, id, key, false));
            await scope.AuditAsync(
                $"{kind}.scheduled",
                new AuditDetails(new JsonObject { ["instanceId"] = key }) { EntityId = id },
                ct
            );
        }
    }
}
