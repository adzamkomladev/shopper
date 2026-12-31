using System.Text.Json.Nodes;
using Shopper.Domain;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Workflows;

/// <summary>Wait until a deadline or an explicit action. A null deadline waits only for the action.</summary>
public sealed record CaseWait(DateTimeOffset? Deadline = null, bool Ended = false)
{
    public static readonly CaseWait Done = new(Ended: true);
}

/// <summary>Each case is driven by its own row. A signal merely asks the worker to read it again.</summary>
public abstract class CaseFlow(CommandRunner commands, string kind, bool registration = false)
{
    public string Kind => kind;
    protected CommandRunner Commands => commands;

    protected virtual Task<string?> KeyAsync(CommandScope scope, Guid id, CancellationToken ct) =>
        Task.FromResult<string?>(id.ToString());

    public Task StartAsync(CommandContext context, Guid id, CancellationToken ct) =>
        commands.RunAsync(
            $"{kind}.start",
            context,
            async scope =>
            {
                scope.Registration = registration;
                var key = await KeyAsync(scope, id, ct) ?? throw new RuleException("not_found", "Case not found.");
                if (!await scope.ClaimAsync(key, kind, ct))
                    return new Outcome<bool>(false, null);
                scope.Stage(new CaseMoved(scope.OrgId, kind, id, key, false));
                return new Outcome<bool>(true, About(id, key, "waiting"));
            },
            ct
        );

    /// <summary>A signal may name another record. Runwick needs the original start input to locate the wait.</summary>
    protected virtual async Task<(Guid Id, string? Key)> WakeTargetAsync(CommandScope scope, Guid id, CancellationToken ct) =>
        (id, await KeyAsync(scope, id, ct));

    public Task<bool> WakeAsync(CommandContext context, Guid id, CancellationToken ct) =>
        commands.RunAsync(
            $"{kind}.wake",
            context,
            async scope =>
            {
                scope.Registration = registration;
                var (target, key) = await WakeTargetAsync(scope, id, ct);
                if (key is null || await scope.OwnedAsync(key, kind, ct) != "waiting")
                    return new Outcome<bool>(false, null);
                scope.Stage(new CaseMoved(scope.OrgId, kind, target, key, true));
                return new Outcome<bool>(true, About(id, key, "waiting"));
            },
            ct
        );

    public Task<CaseWait> NextAsync(CommandContext context, Guid id, string key, CancellationToken ct) =>
        commands.RunAsync(
            $"{kind}.advance",
            context,
            async scope =>
            {
                scope.Registration = registration;
                if (await scope.OwnedAsync(key, kind, ct) != "waiting")
                    return new Outcome<CaseWait>(CaseWait.Done, null);
                var wait = await AdvanceAsync(scope, id, key, ct);
                return new Outcome<CaseWait>(wait, null);
            },
            ct
        );

    protected abstract Task<CaseWait> AdvanceAsync(CommandScope scope, Guid id, string key, CancellationToken ct);

    protected async Task<CaseWait> EndAsync(
        CommandScope scope,
        Guid id,
        string key,
        string status,
        string command,
        CancellationToken ct
    )
    {
        await scope.Db.ExecuteAsync(
            $"""
            UPDATE {scope.Runs} SET current_step={status},status='completed',updated_at=now()
            WHERE org_id={scope.OrgId} AND instance_id={key} AND type={kind} AND engine='runwick'
            """,
            ct
        );
        await scope.AuditAsync(command, About(id, key, status), ct);
        return CaseWait.Done;
    }

    protected static AuditDetails About(Guid id, string key, string status) =>
        new(
            new JsonObject
            {
                ["id"] = id.ToString(),
                ["instanceId"] = key,
                ["status"] = status,
            }
        )
        {
            EntityId = id,
        };
}
