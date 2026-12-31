using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Shopper.Domain.Audit;

namespace Shopper.Desktop.Storage;

/// <summary>Who changes the till's data. Nobody is named for what the till does by itself, such as syncing.</summary>
public sealed record LocalActor(Guid? UserId = null, string? Role = null, DateTimeOffset? DeviceTime = null);

/// <summary>What the audit row says about a change.</summary>
/// <param name="ApproverId">Who allowed it with their PIN, when it was not theirs to decide.</param>
public sealed record LocalAudit(
    JsonObject Payload,
    string? Entity = null,
    Guid? EntityId = null,
    Guid? ApproverId = null,
    string? Reason = null
)
{
    /// <summary>For a document that is replaced whole, what it was and what it became.</summary>
    public JsonNode? Before { get; init; }
    public JsonNode? After { get; init; }
}

/// <summary>Runs every change to the till's data in one transaction with its row in the till's own audit chain.</summary>
public sealed class LocalCommands(LocalStore store, Guid orgId, Guid deviceId, Guid branchId, string appVersion)
{
    public Task<T> RunAsync<T>(string command, LocalActor actor, Func<SqliteConnection, (T Result, LocalAudit Audit)> change) =>
        RunAsync(actor, db =>
        {
            var (result, audit) = change(db);
            return (result, command, audit);
        });

    /// <summary>For a change whose outcome decides what it is called, such as a payment that may complete the sale.</summary>
    public Task<T> RunAsync<T>(LocalActor actor, Func<SqliteConnection, (T Result, string Command, LocalAudit Audit)> change) =>
        store.WriteAsync(db =>
        {
            var (result, command, audit) = change(db);
            Append(db, command, actor, audit);
            return result;
        });

    private void Append(SqliteConnection db, string command, LocalActor actor, LocalAudit audit)
    {
        var last = db.First($"SELECT chain_seq, hash FROM till_audit WHERE org_id = {orgId} ORDER BY chain_seq DESC LIMIT 1", r =>
            (Seq: r.GetInt64(0), Hash: r.GetString(1))
        );
        var entry = new AuditEntry
        {
            Id = Guid.CreateVersion7(),
            OrgId = orgId,
            ActorId = actor.UserId,
            Role = actor.Role,
            DeviceId = deviceId,
            BranchId = branchId,
            Entity = audit.Entity,
            EntityId = audit.EntityId,
            ApproverId = audit.ApproverId,
            Reason = audit.Reason,
            Before = Redaction.Redact(audit.Before),
            After = Redaction.Redact(audit.After),
            AppVersion = appVersion,
            Command = command,
            Payload = Redaction.Redact(audit.Payload)!,
            ChainSeq = last.Seq + 1,
            PrevHash = last.Hash ?? AuditEntry.Genesis,
            CreatedAt = DateTimeOffset.FromUnixTimeMilliseconds(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()),
            DeviceTime = actor.DeviceTime,
        };
        var created = entry.CreatedAt.ToUnixTimeMilliseconds();
        db.Execute(
            $"""
            INSERT INTO till_audit (id, org_id, actor_id, role, device_id, branch_id, device_time, approver_id, reason,
              entity, entity_id, before, after, app_version, command, payload, chain_seq, prev_hash, hash, created_at, updated_at)
            VALUES ({entry.Id}, {orgId}, {entry.ActorId}, {entry.Role}, {deviceId}, {branchId},
              {entry.DeviceTime?.ToUnixTimeMilliseconds()}, {entry.ApproverId}, {entry.Reason}, {entry.Entity}, {entry.EntityId},
              {entry.Before}, {entry.After}, {appVersion}, {command},
              {entry.Payload}, {entry.ChainSeq}, {entry.PrevHash}, {entry.Hash()}, {created}, {created})
            """
        );
    }
}
