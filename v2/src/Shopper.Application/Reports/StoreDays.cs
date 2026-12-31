using System.Text.Json.Nodes;
using Shopper.Application.Access;
using Shopper.Application.Payments;
using Shopper.Domain;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Reports;

public sealed record StoreHours(DateTimeOffset Opens, DateTimeOffset Closes);

/// <summary>Each day fixes its opening and closing times once. At 00:05 it hands over to the next day.</summary>
public sealed class StoreDays(CommandRunner commands, IMomoProvider provider)
{
    public static string Key(Guid org, Guid store, DateOnly day) => $"store-day_{org}_{store}_{day:yyyy-MM-dd}";

    public Task<bool> StartAsync(CommandContext context, Guid store, DateOnly day, CancellationToken ct) =>
        commands.RunAsync(
            "store-day.start",
            context,
            async scope =>
            {
                var today = Accra.Day(DateTimeOffset.UtcNow);
                if (day < today.AddDays(-31) || day > today.AddDays(1))
                    throw new RuleException("MALFORMED", "Choose a day within the past month or tomorrow.");
                if (
                    context.ActorId is not { } actor
                    || !await Grants.HoldsAsync(scope.Db, scope.OrgId, actor, "store.write", null, DateTimeOffset.UtcNow, ct)
                    || (await Grants.BranchesAsync(scope.Db, scope.OrgId, actor, ct)).Count > 0
                )
                    throw new RuleException("FORBIDDEN", "You need permission across this shop to start its daily schedule.");
                if (
                    !await scope.Db.FirstAsync(
                        $"SELECT true FROM store WHERE org_id={scope.OrgId} AND id={store}",
                        r => r.GetBoolean(0),
                        ct
                    )
                )
                    throw new RuleException("NOT_FOUND", "Store not found.");
                var started = await QueueAsync(scope, store, day, ct);
                return new Outcome<bool>(started, started ? new AuditDetails(Details(store, day)) : null);
            },
            ct
        );

    internal static async Task<bool> QueueAsync(CommandScope scope, Guid store, DateOnly day, CancellationToken ct)
    {
        var key = Key(scope.OrgId, store, day);
        if (
            await scope.Db.FirstAsync(
                $"SELECT true FROM workflow_run WHERE org_id={scope.OrgId} AND instance_id={key}",
                r => r.GetBoolean(0),
                ct
            )
        )
            return false;
        await scope.ClaimAsync(key, "store-day", ct);
        await scope.Db.ExecuteAsync(
            $"INSERT INTO store_day (org_id,store_id,day) VALUES ({scope.OrgId},{store},{day}) ON CONFLICT DO NOTHING",
            ct
        );
        scope.Stage(new DayScheduled(scope.OrgId, store, day));
        return true;
    }

    public async Task<StoreHours> OpenAsync(CommandContext context, Guid store, DateOnly day, CancellationToken ct)
    {
        var output = await commands.RunStepAsync(
            "store-day.open",
            context,
            new Checkpoint(Key(context.OrgId, store, day), "store-day", "open", "waiting"),
            async scope =>
            {
                var hours = await scope.Db.FirstAsync(
                    $"""
                    SELECT ({day}::date+opens_at) AT TIME ZONE 'UTC',({day}::date+closes_at) AT TIME ZONE 'UTC'
                    FROM store WHERE org_id={scope.OrgId} AND id={store}
                    """,
                    r => new StoreHours(r.Time(0), r.Time(1)),
                    ct
                ) ?? throw new RuleException("NOT_FOUND", "Store not found.");
                var result = Details(store, day);
                result["opens"] = IsoTime.Format(hours.Opens);
                result["closes"] = IsoTime.Format(hours.Closes);
                return new Outcome<JsonObject>(result, new AuditDetails(result));
            },
            ct
        );
        return new StoreHours(
            DateTimeOffset.Parse(output["opens"]!.GetValue<string>()),
            DateTimeOffset.Parse(output["closes"]!.GetValue<string>())
        );
    }

    public Task StepAsync(CommandContext context, Guid store, DateOnly day, string step, CancellationToken ct) =>
        commands.RunStepAsync(
            $"store-day.{step}",
            context,
            new Checkpoint(Key(context.OrgId, store, day), "store-day", step, step == "close" ? "completed" : "waiting"),
            async scope =>
            {
                var result = Details(store, day);
                if (step == "opened")
                    await scope.Db.ExecuteAsync(
                        $"""
                        UPDATE store_day SET status='open',opened_at=now(),updated_at=now()
                        WHERE org_id={scope.OrgId} AND store_id={store} AND day={day} AND status='pending'
                        """,
                        ct
                    );
                if (step is "reminder" or "close")
                {
                    var branches = await scope.Db.QueryAsync(
                        $"SELECT id FROM branch WHERE org_id={scope.OrgId} AND store_id={store}",
                        r => r.GetGuid(0),
                        ct
                    );
                    var summary =
                        branches.Count == 0
                            ? new DayComparison(0, 0, [])
                            : await DayComparison.ReadAsync(scope.Db, scope.OrgId, [.. branches], day, ct);
                    result["missing"] = summary.Snapshot()["missing"]!.DeepClone();
                    if (step == "close")
                    {
                        var snapshot = summary.Snapshot();
                        await scope.Db.ExecuteAsync(
                            $"UPDATE store_day SET summary={snapshot} WHERE org_id={scope.OrgId} AND store_id={store} AND day={day}",
                            ct
                        );
                        snapshot["storeId"] = store.ToString();
                        snapshot["day"] = day.ToString("yyyy-MM-dd");
                        await scope.AuditAsync("store-day.summary", new AuditDetails(snapshot), ct);
                    }
                }
                if (step == "close")
                {
                    await scope.Db.ExecuteAsync(
                        $"""
                        UPDATE store_day SET status='closed',closed_at=now(),updated_at=now()
                        WHERE org_id={scope.OrgId} AND store_id={store} AND day={day} AND status='open'
                        """,
                        ct
                    );
                    if (await DailyAnchor.QueueAsync(scope, day, ct) && provider.Ready)
                        scope.Stage(new SettlementRequested(scope.OrgId, day, Guid.CreateVersion7()));
                    result["next"] = await QueueAsync(scope, store, day.AddDays(1), ct);
                }
                return new Outcome<JsonObject>(result, new AuditDetails(result));
            },
            ct
        );

    private static JsonObject Details(Guid store, DateOnly day) =>
        new() { ["storeId"] = store.ToString(), ["day"] = day.ToString("yyyy-MM-dd") };
}
