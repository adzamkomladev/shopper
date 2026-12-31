using System.Text.Json.Nodes;
using Npgsql;
using Shopper.Domain;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Archives;

public sealed class ArchiveExports(CommandRunner commands, NpgsqlDataSource source)
{
    public static string Key(Guid org, Guid job) => $"export-archive_{org}_{job}";

    public Task RequestAsync(CommandContext context, Guid job, CancellationToken ct) =>
        commands.RunAsync(
            "export.archive.start",
            context,
            async scope =>
            {
                return await StartAsync(scope, job, ct);
            },
            ct
        );

    internal static async Task<Outcome<bool>> StartAsync(CommandScope scope, Guid job, CancellationToken ct)
    {
        await ArchiveFiles.RequireAsync(scope, "export.run", ct);
        if (!await scope.ClaimAsync(Key(scope.OrgId, job), "export-archive", ct))
            return new Outcome<bool>(false, null);
        if (
            await scope.Db.FirstAsync(
                $"SELECT true FROM export_job WHERE org_id={scope.OrgId} AND status='running'",
                r => r.GetBoolean(0),
                ct
            )
        )
            throw new RuleException("CONFLICT", "An archive is already running.");
        await scope.Db.ExecuteAsync(
            $"""
            INSERT INTO export_job (id,org_id,requested_by) VALUES ({job},{scope.OrgId},{scope.Context.ActorId})
            """,
            ct
        );
        scope.Stage(new ExportRequested(scope.OrgId, job));
        return new Outcome<bool>(
            true,
            new AuditDetails(new JsonObject { ["jobId"] = job.ToString() }) { Entity = "export_job", EntityId = job }
        );
    }

    public async Task<string> AttemptAsync(CommandContext context, Guid job, int attempt, CancellationToken ct)
    {
        var key = Key(context.OrgId, job);
        await using (var db = await source.OpenConnectionAsync(ct))
        {
            var prior = await db.FirstAsync(
                $"""
                SELECT e.status,s.output->>'status' FROM export_job e LEFT JOIN workflow_step s ON s.org_id=e.org_id
                  AND s.instance_id={key} AND s.name={$"inventory-{attempt}"}
                WHERE e.org_id={context.OrgId} AND e.id={job}
                """,
                r => r.Text(1) ?? r.GetString(0),
                ct
            ) ?? throw new RuleException("NOT_FOUND", "Export not found.");
            if (prior != "running")
                return prior;
        }
        // The slow read never holds the command lock against a sale.
        Inventory? inventory;
        try
        {
            inventory = await ArchiveInventory.BuildAsync(source, context, ct);
        }
        catch (NpgsqlException) when (!ct.IsCancellationRequested)
        {
            inventory = null;
        }
        var state =
            inventory is not null ? "inventoried"
            : attempt >= 3 ? "failed"
            : "waiting";
        var at = new Checkpoint(key, "export-archive", $"inventory-{attempt}", state == "failed" ? "failed" : "waiting");
        var result = await commands.RunStepAsync(
            "export.archive.inventory",
            context,
            at,
            async scope =>
            {
                if (await scope.OwnedAsync(key, "export-archive", ct) != "waiting")
                    throw new RuleException("CONFLICT", "Another workflow owns this export.");
                if (inventory is not null)
                    await ArchiveFiles.SaveAsync(scope, $"exports/{job}/inventory.json", inventory.Json, ct);
                if (state != "waiting")
                    await scope.Db.ExecuteAsync(
                        $"""
                        UPDATE export_job SET status={state},rows={inventory?.Rows ?? 0},missing_blobs={inventory?.Missing ?? 0},
                          error={(inventory is null ? "Could not inventory this shop." : null)},updated_at=now()
                        WHERE org_id={scope.OrgId} AND id={job} AND status='running'
                        """,
                        ct
                    );
                var output = new JsonObject
                {
                    ["status"] = state,
                    ["rows"] = inventory?.Rows,
                    ["missing"] = inventory?.Missing,
                };
                return new Outcome<JsonObject>(output, new AuditDetails(output) { Entity = "export_job", EntityId = job });
            },
            ct
        );
        return result["status"]!.GetValue<string>();
    }
}
