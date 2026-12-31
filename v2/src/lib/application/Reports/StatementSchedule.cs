using System.Text.Json.Nodes;
using Shopper.Application.Access;
using Shopper.Application.Workflows;
using Shopper.Domain;
using Shopper.Domain.Access;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Reports;

public sealed record StatementSettings(string Schedule, int Day, string[] Channels, string MinBalance);

public sealed class StatementSchedule(CommandRunner commands) : CaseFlow(commands, "statements")
{
    public Task<bool> SetAsync(CommandContext context, StatementSettings settings, CancellationToken ct) =>
        Commands.RunAsync(
            "statement.settings.set",
            context,
            async scope =>
            {
                if (
                    context.ActorId is not { } actor
                    || !await Grants.HoldsAsync(
                        scope.Db,
                        scope.OrgId,
                        actor,
                        Permissions.ManageCustomers,
                        null,
                        DateTimeOffset.UtcNow,
                        ct
                    )
                    || (await Grants.BranchesAsync(scope.Db, scope.OrgId, actor, ct)).Count > 0
                )
                    throw new RuleException("FORBIDDEN", "You need customer permissions across the shop.");
                return await ApplyAsync(scope, settings, ct);
            },
            ct
        );

    internal static async Task<Outcome<bool>> ApplyAsync(CommandScope scope, StatementSettings settings, CancellationToken ct)
    {
        if (
            settings.Schedule is not ("off" or "monthly")
            || settings.Day is < 1 or > 28
            || (settings.Schedule == "monthly" && settings.Channels.Length == 0)
            || settings.Channels.Any(c => c is not ("sms" or "email"))
            || !Money.TryParse(settings.MinBalance, out var floor)
            || floor < 0
        )
            throw new RuleException("MALFORMED", "Choose a day from 1 to 28, a minimum balance and how to send statements.");
        var key = scope.OrgId.ToString();
        var first = await scope.ClaimAsync(key, "statements", ct);
        var channels = settings.Channels.Distinct().ToArray();
        await scope.Db.ExecuteAsync(
            $"""
            UPDATE org SET statement_schedule={settings.Schedule},statement_day={settings.Day},
              statement_channels={channels},statement_min_balance={floor},updated_at=now() WHERE id={scope.OrgId}
            """,
            ct
        );
        scope.Stage(new CaseMoved(scope.OrgId, "statements", scope.OrgId, key, !first));
        var audit = new JsonObject
        {
            ["schedule"] = settings.Schedule,
            ["day"] = settings.Day,
            ["minBalance"] = floor,
            ["channels"] = new JsonArray([.. channels.Select(c => JsonValue.Create(c))]),
        };
        return new Outcome<bool>(true, new AuditDetails(audit) { Entity = "org", EntityId = scope.OrgId });
    }

    protected override async Task<CaseWait> AdvanceAsync(CommandScope scope, Guid id, string key, CancellationToken ct)
    {
        var settings = await scope.Db.FirstAsync(
            $"""
            SELECT o.statement_day,o.statement_channels,o.statement_min_balance,a.actor_id,a.created_at,
              EXISTS (SELECT FROM statement_delivery d WHERE d.org_id=o.id)
            FROM org o JOIN audit_log a ON a.org_id=o.id AND a.command='statement.settings.set'
            WHERE o.id={scope.OrgId} AND o.statement_schedule='monthly' ORDER BY a.chain_seq DESC LIMIT 1
            """,
            r => new
            {
                Day = r.GetInt32(0),
                Channels = r.GetFieldValue<string[]>(1),
                Floor = r.GetInt64(2),
                Actor = r.GetGuid(3),
                Changed = r.Time(4),
                Delivered = r.GetBoolean(5),
            },
            ct
        );
        if (settings is null)
            return new CaseWait();
        var now = DateTimeOffset.UtcNow;
        var due = new DateTimeOffset(now.Year, now.Month, settings.Day, 0, 0, 0, TimeSpan.Zero);
        if (due > now)
            due = due.AddMonths(-1);
        var first = new DateOnly(due.Year, due.Month, 1);
        var from = first.AddMonths(-1);
        var to = first.AddDays(-1);
        // One customer's delivery never proves the month ran. The checkpoint and NOT EXISTS below prevent duplicates.
        if (settings.Delivered || settings.Changed <= due)
        {
            var step = new Checkpoint(key, Kind, $"period-{from:yyyy-MM}", "waiting");
            var result = await CommandRunner.StepAsync(
                scope,
                step,
                async current =>
                {
                    var deliveries = await current.Db.QueryAsync(
                        $"""
                        WITH eligible AS MATERIALIZED (
                          SELECT uuidv7() AS link,c.id,channel FROM customer c CROSS JOIN unnest({settings.Channels}) channel
                          WHERE c.org_id={scope.OrgId} AND c.archived_at IS NULL AND (channel='sms' OR nullif(c.email,'') IS NOT NULL)
                            AND NOT EXISTS (SELECT FROM statement_delivery d WHERE d.org_id=c.org_id AND d.customer_id=c.id
                              AND d.period_from={from} AND d.period_to={to} AND d.channel=channel.channel)
                            AND ((SELECT coalesce(sum(e.amount),0) FROM credit_entry e WHERE e.org_id=c.org_id AND e.customer_id=c.id)
                                >= greatest(1,{settings.Floor})
                              OR EXISTS (SELECT FROM credit_entry e WHERE e.org_id=c.org_id AND e.customer_id=c.id
                                AND (e.occurred_at AT TIME ZONE 'UTC')::date BETWEEN {from} AND {to}))
                        ), links AS (
                          INSERT INTO statement_link(id,org_id,customer_id,period_from,period_to,expires_at,created_by)
                          SELECT link,{scope.OrgId},id,{from},{to},now()+interval '30 days',{settings.Actor} FROM eligible RETURNING id
                        )
                        INSERT INTO statement_delivery(org_id,customer_id,link_id,channel,period_from,period_to,actor_id)
                        SELECT {scope.OrgId},e.id,e.link,e.channel,{from},{to},{settings.Actor} FROM eligible e JOIN links l ON e.link=l.id
                        RETURNING id
                        """,
                        r => r.GetGuid(0),
                        ct
                    );
                    foreach (var delivery in deliveries)
                        current.Stage(new StatementDue(scope.OrgId, delivery));
                    var output = new JsonObject { ["month"] = from.ToString("yyyy-MM"), ["queued"] = deliveries.Count };
                    return new Outcome<JsonObject>(output, new AuditDetails(output));
                },
                ct
            );
            if (result.Audit is { } audit)
                await scope.AuditAsync("statement.generate", audit, ct);
        }
        return new CaseWait(due.AddMonths(1));
    }
}
