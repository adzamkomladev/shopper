using Npgsql;
using Shopper.Domain.Receipts;
using Shopper.Persistence;

namespace Shopper.Application.Store;

public sealed record PurchaseRow(Guid Id, string? Number, string Branch, DateTimeOffset At, long? Total, bool Pdf);

public sealed record PointRow(DateTimeOffset At, string Reason, int Points);

public sealed record PointHistory(bool Enabled, long Points, string? Tier, List<PointRow> Entries);

/// <summary>Find all and only the sales and points earned against this verified phone, including merged records.</summary>
public sealed class Purchases(Guid org, Guid[] customers, bool relay)
{
    public static async Task<Purchases> ForAsync(NpgsqlConnection db, Guid org, ShopSession who, CancellationToken ct)
    {
        var relay = await db.FirstAsync($"SELECT mode='relay' FROM org WHERE id={org}", r => r.GetBoolean(0), ct);
        var ids = relay
            ? await db.QueryAsync(
                $"SELECT id FROM relay_customer WHERE org_id={org} AND phone={who.Phone} ORDER BY id",
                r => r.GetGuid(0),
                ct
            )
            : await db.QueryAsync(
                $"""
                WITH RECURSIVE mine(id) AS (
                    SELECT id FROM customer WHERE org_id={org} AND phone={who.Phone} AND merged_into_id IS NULL
                    UNION SELECT c.id FROM customer c JOIN mine m ON m.id=c.merged_into_id WHERE c.org_id={org})
                SELECT id FROM mine
                """,
                r => r.GetGuid(0),
                ct
            );
        return new Purchases(org, [.. ids], relay);
    }

    public Task<List<PurchaseRow>> ListAsync(NpgsqlConnection db, CancellationToken ct) =>
        db.QueryAsync(
            $"""
            SELECT s.id,s.receipt_number,b.name,s.occurred_at,s.total,
              coalesce(f.sale_id IS NOT NULL OR a.verified_sha256=a.sha256,false)
            FROM sale s JOIN branch b ON b.org_id=s.org_id AND b.id=s.branch_id
            LEFT JOIN browser_receipt f ON f.org_id=s.org_id AND f.sale_id=s.id
            LEFT JOIN asset a ON a.org_id=s.org_id AND a.id=s.receipt_asset_id AND a.purpose='sale_receipt'
            WHERE NOT {relay} AND s.org_id={org} AND s.customer_id=ANY({customers})
            UNION ALL
            SELECT id,receipt_number,branch_name,occurred_at,total,false FROM relay_receipt
            WHERE {relay} AND org_id={org} AND customer_id=ANY({customers})
            ORDER BY occurred_at DESC,id DESC LIMIT 100
            """,
            r => new PurchaseRow(r.GetGuid(0), r.Text(1), r.GetString(2), r.Time(3), r.Maybe<long>(4), r.GetBoolean(5)),
            ct
        );

    public Task<ReceiptDocument?> ReceiptAsync(NpgsqlConnection db, Guid sale, CancellationToken ct) =>
        db.FirstAsync(
            $"""
            SELECT receipt::text FROM sale WHERE NOT {relay} AND org_id={org} AND id={sale} AND customer_id=ANY({customers})
            UNION ALL
            SELECT receipt::text FROM relay_receipt WHERE {relay} AND org_id={org} AND id={sale} AND customer_id=ANY({customers})
            """,
            r => r.Text(0) is { } json ? StoredReceipts.Read(json) : null,
            ct
        );

    public async Task<PointHistory> PointsAsync(NpgsqlConnection db, CancellationToken ct)
    {
        if (relay)
            return await RelayAsync(db, ct);
        var info = await db.FirstAsync(
            $"""
            SELECT loyalty_enabled,
              (SELECT coalesce(sum(points),0)::bigint FROM loyalty_entry WHERE org_id={org} AND customer_id=ANY({customers})),
              (SELECT name FROM loyalty_tier WHERE org_id={org} AND archived_at IS NULL AND min_spend<=(
                SELECT coalesce(sum(total),0) FROM sale WHERE org_id={org} AND customer_id=ANY({customers})
                  AND occurred_at>now()-interval '365 days' AND occurred_at<=now())
                ORDER BY min_spend DESC,earn_bps DESC LIMIT 1) FROM org WHERE id={org}
            """,
            r => (Enabled: r.GetBoolean(0), Points: r.GetInt64(1), Tier: r.Text(2)),
            ct
        );
        var entries = await db.QueryAsync(
            $"""
            SELECT occurred_at,reason,points FROM loyalty_entry WHERE org_id={org} AND customer_id=ANY({customers})
            ORDER BY occurred_at DESC,id DESC LIMIT 50
            """,
            r => new PointRow(r.Time(0), r.GetString(1), r.GetInt32(2)),
            ct
        );
        return new PointHistory(info.Enabled, info.Points, info.Enabled && customers.Length > 0 ? info.Tier : null, entries);
    }

    private async Task<PointHistory> RelayAsync(NpgsqlConnection db, CancellationToken ct)
    {
        if (customers.Length == 0)
            return new(false, 0, null, []);
        var first = customers[0];
        var info = await db.FirstAsync(
            $"""
            SELECT (points->>'enabled')::boolean,(points->>'points')::bigint,points->'tier'->>'name'
            FROM relay_customer WHERE org_id={org} AND id={first}
            """,
            r => (Enabled: r.GetBoolean(0), Points: r.GetInt64(1), Tier: r.Text(2)),
            ct
        );
        var entries = await db.QueryAsync(
            $"""
            SELECT (e->>'occurredAt')::timestamptz,e->>'reason',(e->>'points')::int
            FROM relay_customer c, jsonb_array_elements(c.points->'entries') e
            WHERE c.org_id={org} AND c.id={first} LIMIT 50
            """,
            r => new PointRow(r.Time(0), r.GetString(1), r.GetInt32(2)),
            ct
        );
        return new PointHistory(info.Enabled, info.Points, info.Tier, entries);
    }
}
