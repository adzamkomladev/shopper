using System.Text.Json.Nodes;
using Npgsql;
using Shopper.Contracts;
using Shopper.Domain;
using Shopper.Domain.Audit;
using Shopper.Persistence;

namespace Shopper.Application.Management;

internal sealed partial record Desk
{
    private async Task<Section> IntegrityAsync(CancellationToken ct)
    {
        var rows = await Db.QueryAsync(
            $"""
            SELECT a.id,a.actor_id,a.role,a.device_id,a.branch_id,a.approver_id,a.reason,a.entity,a.entity_id::text,
                a.before::text,a.after::text,a.app_version,a.command,a.payload::text,a.chain_seq,a.prev_hash,
                a.created_at,a.device_time,a.hash,
                (SELECT hash FROM audit_log prev WHERE prev.org_id=a.org_id AND prev.chain_seq=a.chain_seq-1),
                (SELECT bool_and(hash=a.hash) FROM audit_anchor WHERE org_id=a.org_id AND stream='org' AND chain_seq=a.chain_seq)
            FROM audit_log a WHERE a.org_id={Org} AND a.chain_seq IS NOT NULL
              AND a.created_at>=({Day}::date::timestamp AT TIME ZONE 'UTC') AND a.created_at<({Day.AddDays(
                1
            )}::date::timestamp AT TIME ZONE 'UTC')
              AND (a.command ILIKE {Pattern} OR a.chain_seq::text ILIKE {Pattern})
            ORDER BY a.chain_seq DESC LIMIT {Limit} OFFSET {Offset}
            """,
            r =>
            {
                var link = Link(r);
                var entry = link.Entry;
                var previous = entry.ChainSeq == 1 ? AuditEntry.Genesis : r.Text(19);
                var anchored = r.Maybe<bool>(20);
                var valid = entry.PrevHash == previous && link.Valid && anchored != false;
                return new DeskRow(
                    entry.Id.ToString(),
                    $"#{entry.ChainSeq} · {entry.Command}",
                    $"{entry.CreatedAt:HH:mm:ss} · {r.GetString(18)}",
                    !valid ? "Mismatch"
                        : anchored == true ? "Anchored"
                        : "Verified",
                    "",
                    []
                );
            },
            ct
        );
        return new(
            "The list checks shop entries for this day. Verify all to check the entire shop and till history, including daily anchors.",
            [new("verify", "Verify all", [])],
            rows
        );
    }

    public async Task<DeskResult> VerifyAsync(CancellationToken ct)
    {
        var legacy = await Db.FirstAsync(
            $"SELECT id FROM audit_log WHERE org_id={Org} AND chain_seq IS NULL LIMIT 1",
            r => r.GetGuid(0),
            ct
        );
        if (legacy != Guid.Empty)
            throw new RuleException("CONFLICT", $"Shop entry {legacy} has no hash. Check the original history.");

        var anchors = await Db.QueryAsync(
            $"SELECT stream,chain_seq,hash FROM audit_anchor WHERE org_id={Org}",
            r => (Stream: r.GetString(0), Sequence: r.GetInt64(1), Hash: r.GetString(2)),
            ct
        );
        var streams = await Db.QueryAsync(
            $"SELECT DISTINCT stream_id::text FROM device_audit WHERE org_id={Org}",
            r => r.GetString(0),
            ct
        );
        var all = streams.Concat(anchors.Select(a => a.Stream)).Append("org").Distinct().ToArray();
        long total = 0;
        foreach (var stream in all)
        {
            var marks = anchors.Where(a => a.Stream == stream).ToLookup(a => a.Sequence, a => a.Hash);
            Guid? device =
                stream == "org" ? null
                : Guid.TryParse(stream, out var id) ? id
                : throw Broken(stream, 0, "unknown anchor stream");
            var previous = AuditEntry.Genesis;
            long sequence = 0;
            if (marks[0].Any(hash => hash != previous))
                throw Broken(stream, 0, "anchor mismatch");

            while (true)
            {
                var page = await Db.QueryAsync(
                    $"""
                    SELECT id,actor_id,role,device_id,branch_id,approver_id,reason,entity,entity_id::text,
                        before::text,after::text,app_version,command,payload::text,chain_seq,prev_hash,created_at,device_time,hash
                    FROM audit_log WHERE org_id={Org} AND {device}::uuid IS NULL AND chain_seq>{sequence}
                    UNION ALL
                    SELECT id,actor_id,role,device_id,branch_id,approver_id,reason,entity,entity_id,
                        before::text,after::text,app_version,command,payload::text,chain_seq,prev_hash,created_at,device_time,hash
                    FROM device_audit WHERE org_id={Org} AND stream_id={device} AND chain_seq>{sequence}
                    ORDER BY chain_seq LIMIT 500
                    """,
                    Link,
                    ct
                );
                foreach (var link in page)
                {
                    if (link.Entry.ChainSeq != ++sequence)
                        throw Broken(stream, sequence, "missing entry");
                    if (link.Entry.PrevHash != previous || !link.Valid)
                        throw Broken(stream, sequence, "hash mismatch");
                    if (marks[sequence].Any(hash => hash != link.Hash))
                        throw Broken(stream, sequence, "anchor mismatch");
                    previous = link.Hash;
                }
                if (page.Count < 500)
                    break;
            }
            if (marks.Any(group => group.Key > sequence))
                throw Broken(stream, sequence + 1, "missing history before an anchor");
            total += sequence;
        }
        return new($"Verified {total} entries across {all.Length} audit streams.");
    }

    private static RuleException Broken(string stream, long sequence, string reason) =>
        new("CONFLICT", $"Audit stream {stream}, entry {sequence} — {reason}. Check the original history.");

    private (AuditEntry Entry, string Hash, bool Valid) Link(NpgsqlDataReader r)
    {
        var entry = new AuditEntry
        {
            Id = r.GetGuid(0),
            OrgId = Org,
            ActorId = r.Maybe<Guid>(1),
            Role = r.Text(2),
            DeviceId = r.Maybe<Guid>(3),
            BranchId = r.Maybe<Guid>(4),
            ApproverId = r.Maybe<Guid>(5),
            Reason = r.Text(6),
            Entity = r.Text(7),
            Before = r.Text(9) is { } before ? JsonNode.Parse(before) : null,
            After = r.Text(10) is { } after ? JsonNode.Parse(after) : null,
            AppVersion = r.GetString(11),
            Command = r.GetString(12),
            Payload = JsonNode.Parse(r.GetString(13))!,
            ChainSeq = r.GetInt64(14),
            PrevHash = r.GetString(15),
            CreatedAt = r.Time(16),
            DeviceTime = r.Maybe<DateTimeOffset>(17),
        };

        var hash = r.GetString(18);
        return (entry, hash, entry.Payload is not null && entry.Hash(r.Text(8)) == hash);
    }
}
