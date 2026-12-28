using System.Text.Json.Nodes;
using Npgsql;

namespace Shopper.Persistence.Commands;

/// <summary>A durable step of a workflow. The instance id is the business key, so a restart finds what it already did.</summary>
public sealed record Checkpoint(string InstanceId, string Type, string Step, string Status);

/// <summary>
/// Every mutation runs here: one transaction holding the organization's lock, its audit row, and the jobs it announces.
/// </summary>
public sealed class CommandRunner(NpgsqlDataSource source, IJobOutbox jobs)
{
    public async Task<T> RunAsync<T>(
        string name,
        CommandContext context,
        Func<CommandScope, Task<Outcome<T>>> run,
        CancellationToken ct = default
    )
    {
        await using var connection = await source.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        var scope = new CommandScope(connection, transaction, context, jobs);
        // Taken before any business lock: commands of one organization queue here and cannot deadlock or fork the chain.
        await connection.ExecuteAsync($"SELECT pg_advisory_xact_lock(hashtextextended({context.OrgId.ToString()}, 0))", ct);
        var outcome = await run(scope);
        if (outcome.Audit is { } audit)
            await scope.AuditAsync(name, audit, ct);
        await scope.StageJobsAsync(ct);
        await transaction.CommitAsync(ct);
        return outcome.Output;
    }

    /// <summary>Only the first caller can send the request. A replay must resolve the original outcome.</summary>
    public async Task<bool> ClaimStepAsync(
        string name,
        CommandContext context,
        Checkpoint at,
        JsonObject audit,
        CancellationToken ct
    )
    {
        var token = Guid.CreateVersion7().ToString();
        var saved = await RunStepAsync(
            name,
            context,
            at,
            _ => Task.FromResult(new Outcome<JsonObject>(new JsonObject { ["by"] = token }, new AuditDetails(audit))),
            ct
        );
        return saved["by"]!.GetValue<string>() == token;
    }

    /// <summary>
    /// A workflow step. Its output is saved with its effects, so a step that committed before the process died returns
    /// the same answer instead of running again.
    /// </summary>
    public Task<JsonObject> RunStepAsync(
        string name,
        CommandContext context,
        Checkpoint at,
        Func<CommandScope, Task<Outcome<JsonObject>>> run,
        CancellationToken ct = default
    ) =>
        RunAsync(
            name,
            context,
            async scope =>
            {
                var saved = await scope.Db.FirstAsync(
                    $"SELECT output::text FROM workflow_step WHERE org_id = {scope.OrgId} AND instance_id = {at.InstanceId} AND name = {at.Step}",
                    r => r.GetString(0),
                    ct
                );
                if (saved is not null)
                    return new Outcome<JsonObject>(JsonNode.Parse(saved)!.AsObject(), null);
                var outcome = await run(scope);
                await scope.Db.ExecuteAsync(
                    $"""
                    INSERT INTO workflow_run (org_id, instance_id, business_key, type, current_step, status)
                    VALUES ({scope.OrgId}, {at.InstanceId}, {at.InstanceId}, {at.Type}, {at.Step}, {at.Status})
                    ON CONFLICT (org_id, instance_id)
                    DO UPDATE SET current_step = excluded.current_step, status = excluded.status, updated_at = now()
                    """,
                    ct
                );
                await scope.Db.ExecuteAsync(
                    $"INSERT INTO workflow_step (org_id, instance_id, name, output) VALUES ({scope.OrgId}, {at.InstanceId}, {at.Step}, {outcome.Output})",
                    ct
                );
                if (outcome.Audit is not { } audit)
                    return outcome;
                var payload = audit.Payload.DeepClone().AsObject();
                payload["workflow"] = new JsonObject
                {
                    ["instanceId"] = at.InstanceId,
                    ["businessKey"] = at.InstanceId,
                    ["type"] = at.Type,
                    ["step"] = at.Step,
                    ["status"] = at.Status,
                };
                return outcome with { Audit = audit with { Payload = payload } };
            },
            ct
        );
}
