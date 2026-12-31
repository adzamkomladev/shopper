using System.Text.Json.Nodes;
using Npgsql;
using Shopper.Domain;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Archives;

public sealed class FiscalArchives(CommandRunner commands)
{
    public static string Key(Guid org, Guid store, DateTimeOffset hour) => $"fiscal-archive_{org}_{store}_{hour:yyyyMMddHH}";

    /// <summary>
    /// Starts the bundle of a UTC hour with the caller's own change. An hour that v1 began is left alone: every bundle
    /// takes all earlier documents that have none, so the store's next one covers it.
    /// </summary>
    /// <returns>False when that hour's bundle was started before.</returns>
    internal static async Task<bool> StartAsync(CommandScope scope, Guid store, DateTimeOffset hour, CancellationToken ct)
    {
        try
        {
            if (!await scope.ClaimAsync(Key(scope.OrgId, store, hour), "fiscal-archive", ct))
                return false;
        }
        catch (RuleException owned) when (owned.Code == "workflow_exists")
        {
            return false;
        }
        scope.Stage(new FiscalHourDue(scope.OrgId, store, hour));
        return true;
    }

    /// <summary>
    /// At start-up: bundles accepted documents that have no archive. When their latest hour was started before, v1 may
    /// have begun it and will not finish it, so the present hour takes them.
    /// </summary>
    public async Task ResumeAsync(NpgsqlDataSource source, string appVersion, CancellationToken ct)
    {
        await using var db = await source.OpenConnectionAsync(ct);
        var waiting = await db.QueryAsync(
            $"""
            SELECT org_id, store_id, date_trunc('hour', max(accepted_at), 'UTC'), date_trunc('hour', now(), 'UTC')
            FROM fiscal_doc WHERE status = 'accepted' AND archive_id IS NULL GROUP BY org_id, store_id
            """,
            r => (Org: r.GetGuid(0), Store: r.GetGuid(1), Latest: r.Time(2), Present: r.Time(3)),
            ct
        );
        foreach (var (org, store, latest, present) in waiting)
        {
            try
            {
                var context = new CommandContext(org, appVersion);
                if (!await RequestAsync(context, store, latest, ct))
                    await RequestAsync(context, store, present, ct);
            }
            catch (RuleException locked) when (locked.Code == "MOVING")
            {
                // Leave the pending documents to the new authority without holding up other shops at boot.
            }
        }
    }

    public Task<bool> RequestAsync(CommandContext context, Guid store, DateTimeOffset hour, CancellationToken ct) =>
        commands.RunAsync(
            "fiscal.archive.requested",
            context,
            async scope =>
            {
                await RequireAsync(scope, store, hour, ct);
                if (!await StartAsync(scope, store, hour, ct))
                    return new Outcome<bool>(false, null);
                return new Outcome<bool>(
                    true,
                    new AuditDetails(new JsonObject { ["storeId"] = store.ToString(), ["hour"] = IsoTime.Format(hour) })
                );
            },
            ct
        );

    public Task ArchiveAsync(CommandContext context, Guid store, DateTimeOffset hour, CancellationToken ct) =>
        commands.RunStepAsync(
            "fiscal.archive",
            context,
            new Checkpoint(Key(context.OrgId, store, hour), "fiscal-archive", "archive", "completed"),
            async scope =>
            {
                await RequireAsync(scope, store, hour, ct);
                if (hour.AddHours(1) > DateTimeOffset.UtcNow)
                    throw new RuleException("INVALID_EVENT", "Wait until this hour has ended.");
                var docs = await scope.Db.QueryAsync(
                    $"""
                    SELECT id,kind,invoice_number,payload::text,sdc_id,sdc_counter,signature,qr,signed_at,accepted_at FROM fiscal_doc
                    WHERE org_id={scope.OrgId} AND store_id={store} AND status='accepted' AND archive_id IS NULL
                      AND accepted_at<{hour.AddHours(1)} ORDER BY accepted_at,id FOR UPDATE
                    """,
                    r => new JsonObject
                    {
                        ["id"] = r.GetGuid(0).ToString(),
                        ["kind"] = r.GetString(1),
                        ["invoiceNumber"] = r.GetString(2),
                        ["payload"] = JsonNode.Parse(r.GetString(3)),
                        ["sdcId"] = r.Text(4),
                        ["counter"] = r.Maybe<long>(5),
                        ["signature"] = r.Text(6),
                        ["qr"] = r.Text(7),
                        ["signedAt"] = r.IsDBNull(8) ? null : IsoTime.Format(r.Time(8)),
                        ["acceptedAt"] = IsoTime.Format(r.Time(9)),
                    },
                    ct
                );
                var output = new JsonObject
                {
                    ["docCount"] = docs.Count,
                    ["hour"] = IsoTime.Format(hour),
                    ["storeId"] = store.ToString(),
                };
                if (docs.Count == 0)
                    return new Outcome<JsonObject>(output, new AuditDetails(output));
                var key = $"fiscal/{store}/{hour:yyyy/MM/dd/HH}.jsonl";
                var file = await ArchiveFiles.SaveAsync(
                    scope,
                    key,
                    string.Join('\n', docs.Select(d => d.ToJsonString())) + "\n",
                    ct
                );
                var archive = Guid.CreateVersion7();
                await scope.Db.ExecuteAsync(
                    $"""
                    INSERT INTO fiscal_archive(id,org_id,store_id,hour,key,doc_count,sha256,bytes)
                    VALUES ({archive},{scope.OrgId},{store},{hour},{key},{docs.Count},{file.Digest},{file.Bytes})
                    """,
                    ct
                );
                var ids = docs.Select(d => Guid.Parse(d["id"]!.ToString())).ToArray();
                await scope.Db.ExecuteAsync(
                    $"""
                    UPDATE fiscal_doc SET archive_id={archive},updated_at=now() WHERE org_id={scope.OrgId} AND id=ANY({ids})
                    """,
                    ct
                );
                output["archiveId"] = archive.ToString();
                return new Outcome<JsonObject>(
                    output,
                    new AuditDetails(output) { Entity = "fiscal_archive", EntityId = archive }
                );
            },
            ct
        );

    private static async Task RequireAsync(CommandScope scope, Guid store, DateTimeOffset hour, CancellationToken ct)
    {
        if (hour.Offset != TimeSpan.Zero || hour.Ticks % TimeSpan.TicksPerHour != 0)
            throw new RuleException("INVALID_EVENT", "Choose the start of a UTC hour.");
        if (
            !await scope.Db.FirstAsync(
                $"SELECT true FROM store WHERE org_id={scope.OrgId} AND id={store}",
                r => r.GetBoolean(0),
                ct
            )
        )
            throw new RuleException("NOT_FOUND", "Store not found.");
    }
}
