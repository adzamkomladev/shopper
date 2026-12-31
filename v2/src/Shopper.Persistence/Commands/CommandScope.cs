using System.Text.Json.Nodes;
using Npgsql;
using Shopper.Domain;
using Shopper.Domain.Audit;

namespace Shopper.Persistence.Commands;

/// <summary>One running command: its connection, its transaction and what it will announce once it commits.</summary>
public sealed class CommandScope(NpgsqlConnection db, NpgsqlTransaction transaction, CommandContext context, IJobOutbox jobs)
{
    private readonly Dictionary<(Guid, string), StoreChanged> _changes = [];
    private readonly HashSet<Job> _jobs = [];

    public NpgsqlConnection Db => db;

    /// <summary>A command narrows this as it learns who approved it or which role acted.</summary>
    public CommandContext Context { get; set; } = context;

    public Guid OrgId => Context.OrgId;

    internal Func<BoxTerms>? Licence { get; init; }

    public required bool Hosted { get; init; }

    public bool Registration { get; set; }
    public CommandTable Runs => Registration ? CommandTable.RegistrationRun : CommandTable.Run;
    internal CommandTable Steps => Registration ? CommandTable.RegistrationStep : CommandTable.Step;
    private CommandTable Audit => Registration ? CommandTable.RegistrationAudit : CommandTable.Audit;

    /// <summary>The last head of a store's topic wins, so one command announces each store once.</summary>
    public void Announce(Guid storeId, string topic, long head) =>
        _changes[(storeId, topic)] = new StoreChanged(OrgId, storeId, topic, head);

    /// <summary>Work to do once this commits. Staging the same job twice does it once.</summary>
    public void Stage(Job job) => _jobs.Add(job);

    internal async Task StageJobsAsync(CancellationToken ct)
    {
        foreach (var job in _changes.Values.Concat(_jobs))
        {
            if (await this.ReserveAsync(job, ct))
                await jobs.StageAsync(job, transaction, ct);
        }
    }

    /// <summary>
    /// Adds one link to the organization's audit chain. The command already holds the chain lock, so it may add a second
    /// row for a side effect without forking the chain.
    /// </summary>
    public async Task AuditAsync(string command, AuditDetails details, CancellationToken ct)
    {
        var last = await db.FirstAsync(
            $"SELECT chain_seq, hash FROM {Audit} WHERE org_id = {OrgId} AND chain_seq IS NOT NULL ORDER BY chain_seq DESC LIMIT 1",
            r => (Seq: r.GetInt64(0), Hash: r.GetString(1)),
            ct
        );
        var now = await db.FirstAsync($"SELECT clock_timestamp()", r => r.Time(0), ct);
        var entry = new AuditEntry
        {
            Id = Guid.CreateVersion7(),
            OrgId = OrgId,
            ActorId = Context.ActorId,
            Role = Context.Role,
            DeviceId = Context.DeviceId,
            BranchId = Context.BranchId,
            ApproverId = Context.ApproverId,
            Reason = Context.Reason,
            DeviceTime = Context.DeviceTime,
            Entity = details.Entity,
            EntityId = details.EntityId,
            Before = Redaction.Redact(details.Before),
            After = Redaction.Redact(details.After),
            AppVersion = Context.AppVersion,
            Command = command,
            Payload = Redaction.Redact(details.Payload) ?? new JsonObject(),
            ChainSeq = last.Seq + 1,
            PrevHash = last.Hash ?? AuditEntry.Genesis,
            CreatedAt = IsoTime.Truncate(now),
        };
        await db.ExecuteAsync(
            $"""
            INSERT INTO {Audit} (id, org_id, actor_id, role, device_id, branch_id, approver_id, reason, device_time, entity,
              entity_id, before, after, app_version, command, payload, chain_seq, prev_hash, hash, created_at, updated_at)
            VALUES ({entry.Id}, {entry.OrgId}, {entry.ActorId}, {entry.Role}, {entry.DeviceId}, {entry.BranchId},
              {entry.ApproverId}, {entry.Reason}, {entry.DeviceTime}, {entry.Entity}, {entry.EntityId}, {entry.Before},
              {entry.After}, {entry.AppVersion}, {entry.Command}, {entry.Payload}, {entry.ChainSeq}, {entry.PrevHash},
              {entry.Hash()}, {entry.CreatedAt}, {entry.CreatedAt})
            """,
            ct
        );
    }
}
