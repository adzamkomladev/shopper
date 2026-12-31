using System.Text.Json;
using System.Text.Json.Nodes;
using Npgsql;
using Shopper.Contracts;
using Shopper.Domain;
using Shopper.Domain.Catalogue;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Changes;

public sealed record FeedRow(string Entity, Guid EntityId, string Op, JsonNode Payload)
{
    public static FeedRow Of(Price price) =>
        new("price", price.Id, "upsert", JsonSerializer.SerializeToNode(price, DomainJson.Default.Price)!);

    public static FeedRow Deleted(string entity, Guid id) => new(entity, id, "delete", new JsonObject { ["id"] = id.ToString() });
}

/// <summary>Each store's ordered feed of catalogue changes. A register holds a cursor into it and catches up from there.</summary>
public static class ChangeFeed
{
    /// <summary>The payload shapes' version, shared with v1 tills.</summary>
    public const int Version = 6;
    public const int LargestPage = 500;
    private const int SnapshotBehind = 50_000;

    /// <summary>
    /// Appends to each store's feed: the update locks the store row, so the numbers are contiguous. Stores are locked in
    /// id order so two commands cannot deadlock.
    /// </summary>
    public static async Task RecordAsync(
        CommandScope scope,
        IReadOnlyList<FeedRow> rows,
        IEnumerable<Guid> storeIds,
        CancellationToken ct
    )
    {
        foreach (var storeId in storeIds.Distinct().OrderBy(id => id.ToString(), StringComparer.Ordinal))
        {
            var head = await AllocateAsync(scope, storeId, rows.Count, ct);
            for (var i = 0; i < rows.Count; i++)
                await scope.Db.ExecuteAsync(
                    $"""
                    INSERT INTO store_change (org_id, store_id, seq, entity, entity_id, op, v, payload)
                    VALUES ({scope.OrgId}, {storeId}, {head - rows.Count + 1 + i}, {rows[i].Entity}, {rows[i].EntityId},
                      {rows[i].Op}, {Version}, {rows[i].Payload})
                    """,
                    ct
                );
            scope.Announce(storeId, Topics.Catalogue, head);
        }
    }

    /// <summary>Takes the store's next numbers and returns the last one. Feed rows and sales share this one order.</summary>
    public static async Task<long> AllocateAsync(CommandScope scope, Guid storeId, int count, CancellationToken ct) =>
        await scope.Db.FirstAsync(
            $"UPDATE store SET last_seq = last_seq + {count} WHERE org_id = {scope.OrgId} AND id = {storeId} RETURNING last_seq",
            r => (long?)r.GetInt64(0),
            ct
        ) ?? throw new RuleException("SCOPE", "That store does not belong to this shop.");

    /// <summary>Every store, or the one holding <paramref name="branchId"/>.</summary>
    public static Task<List<Guid>> AffectedStoresAsync(CommandScope scope, Guid? branchId, CancellationToken ct) =>
        scope.Db.QueryAsync(
            $"""
            SELECT id FROM store WHERE org_id = {scope.OrgId} AND ({branchId}::uuid IS NULL
              OR id = (SELECT store_id FROM branch WHERE org_id = {scope.OrgId} AND id = {branchId}::uuid))
            """,
            r => r.GetGuid(0),
            ct
        );

    /// <summary>
    /// One page, read in one snapshot so a racing commit is wholly in it or wholly after it. A new register, one ahead of
    /// a restored server and one far behind are told to start from a snapshot instead.
    /// </summary>
    public static async Task<PullResponse> PullAsync(
        NpgsqlDataSource source,
        Guid orgId,
        Guid storeId,
        long cursor,
        int limit,
        bool bootstrapped,
        CancellationToken ct
    )
    {
        await using var db = await source.OpenConnectionAsync(ct);
        await using var transaction = await db.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, ct);
        // A connected till may have no sales to upload and no reason to repeat its handshake.
        await Departure.RequireAuthorityAsync(db, orgId, ct);
        var head = await HeadAsync(db, orgId, storeId, ct);
        if ((!bootstrapped && cursor == 0) || cursor > head || head - cursor > SnapshotBehind)
            return new PullResponse(head.ToString(), Snapshot: true);
        var rows = await db.QueryAsync(
            $"""
            SELECT seq, id, entity, entity_id, op, v, payload::text FROM store_change
            WHERE org_id = {orgId} AND store_id = {storeId} AND seq > {cursor} ORDER BY seq LIMIT {limit + 1}
            """,
            r => new Change(
                r.GetInt64(0).ToString(),
                r.GetGuid(1),
                r.GetString(2),
                r.GetGuid(3),
                r.GetString(4),
                (int)r.GetInt32(5),
                JsonDocument.Parse(r.GetString(6)).RootElement
            ),
            ct
        );
        var more = rows.Count > limit;
        List<Change> page = more ? rows[..limit] : rows;
        return new PullResponse(head.ToString(), false, page, more ? page[^1].Seq : head.ToString(), more);
    }

    public static async Task<long> HeadAsync(NpgsqlConnection db, Guid orgId, Guid storeId, CancellationToken ct) =>
        await db.FirstAsync(
            $"SELECT last_seq FROM store WHERE org_id = {orgId} AND id = {storeId}",
            r => (long?)r.GetInt64(0),
            ct
        ) ?? throw new RuleException("SCOPE", "That store does not belong to this shop.");
}
