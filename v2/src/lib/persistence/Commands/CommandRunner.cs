using System.Text.Json.Nodes;
using Npgsql;

namespace Shopper.Persistence.Commands;

/// <summary>A durable step of a workflow. The instance id is the business key, so a restart finds what it already did.</summary>
public sealed record Checkpoint(string InstanceId, string Type, string Step, string Status);

/// <summary>
/// Every mutation runs here: one transaction holding the organization's lock, its audit row, and the jobs it announces.
/// </summary>
public sealed class CommandRunner(NpgsqlDataSource source, IJobOutbox jobs, bool hosted = true, Func<BoxTerms>? licence = null)
{
    /// <summary>A standalone box can inherit cloud invoices in an archive. Only the hosted service owns those terms.</summary>
    public bool Hosted { get; } = hosted;

    public BoxTerms? Licence => licence?.Invoke();

    public async Task<T> RunAsync<T>(
        string name,
        CommandContext context,
        Func<CommandScope, Task<Outcome<T>>> run,
        CancellationToken ct = default
    )
    {
        await using var connection = await source.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        var scope = new CommandScope(connection, transaction, context, jobs) { Hosted = Hosted, Licence = licence };
        // Taken before any business lock: commands of one organization queue here and cannot deadlock or fork the chain.
        await connection.ExecuteAsync($"SELECT pg_advisory_xact_lock(hashtextextended({context.OrgId.ToString()}, 0))", ct);
        if (name is not ("user.login" or "cashier.login"))
            await Departure.RequireAuthorityAsync(connection, context.OrgId, ct, claiming: name == "device.relocate");
        await OfficeAccess.CheckAsync(scope, name, ct);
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
    ) => RunAsync(name, context, scope => StepAsync(scope, at, run, ct), ct);

    /// <summary>Use when the command must read business state under the lock before choosing a step.</summary>
    public static async Task<Outcome<JsonObject>> StepAsync(
        CommandScope scope,
        Checkpoint at,
        Func<CommandScope, Task<Outcome<JsonObject>>> run,
        CancellationToken ct
    )
    {
        await scope.ClaimAsync(at.InstanceId, at.Type, ct);
        var saved = await scope.Db.FirstAsync(
            $"SELECT output::text FROM {scope.Steps} WHERE org_id = {scope.OrgId} AND instance_id = {at.InstanceId} AND name = {at.Step}",
            r => r.GetString(0),
            ct
        );
        if (saved is not null)
            return new Outcome<JsonObject>(JsonNode.Parse(saved)!.AsObject(), null);
        var outcome = await run(scope);
        await scope.Db.ExecuteAsync(
            $"""
            UPDATE {scope.Runs} SET current_step = {at.Step}, status = {at.Status}, updated_at = now()
            WHERE org_id = {scope.OrgId} AND instance_id = {at.InstanceId}
            """,
            ct
        );
        await scope.Db.ExecuteAsync(
            $"INSERT INTO {scope.Steps} (org_id, instance_id, name, output) VALUES ({scope.OrgId}, {at.InstanceId}, {at.Step}, {outcome.Output})",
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
    }
}
