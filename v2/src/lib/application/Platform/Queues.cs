using Npgsql;
using Shopper.Persistence;

namespace Shopper.Application.Platform;

public sealed record VerificationRow(
    string Slug,
    string Shop,
    string? Business,
    int Version,
    DateTimeOffset? Submitted,
    DateOnly? Expires,
    bool Payouts
);

public sealed record RelayHealth(
    string Slug,
    string Shop,
    Guid Licence,
    string Site,
    bool Online,
    bool Revoked,
    DateOnly? Support,
    DateTimeOffset? Seen,
    DateTimeOffset? Published,
    int? Lag,
    string? Billing,
    int Waiting,
    DateTimeOffset? Oldest
);

public sealed record DirectoryPage(
    string View,
    int Page,
    bool Next,
    List<TenantRow> Shops,
    List<VerificationRow> Reviews,
    List<RelayHealth> Relays
);

public sealed class Queues(NpgsqlDataSource source, PlatformOffice office, Tenants shops)
{
    internal const int Size = 50;

    public async Task<DirectoryPage?> ReadAsync(
        string view,
        string search,
        int page,
        bool reviewer,
        bool reader,
        CancellationToken ct
    )
    {
        var offset = (page - 1L) * Size;
        if (view == "shops" && reader)
        {
            var rows = await shops.ListAsync(search, reviewer, offset, ct);
            return new DirectoryPage(view, page, rows.Count > Size, rows.Take(Size).ToList(), [], []);
        }
        if (view == "relays" && reader)
        {
            var boxes = await RelaysAsync(search, offset, ct);
            return new DirectoryPage(view, page, boxes.Count > Size, [], [], boxes.Take(Size).ToList());
        }
        if (!reviewer || view is not ("in_review" or "checks_failed" or "approved" or "expired" or "rejected"))
            return null;
        await using var db = await source.OpenConnectionAsync(ct);
        var cases = await db.QueryAsync(
            $"""
            SELECT o.slug,o.name,k.business_name,k.version,k.submitted_at,k.expires_on,k.subaccount_code IS NOT NULL
            FROM kyb_case k JOIN org o ON o.id=k.org_id
            WHERE o.id<>{office.Id} AND k.status={view}
              AND strpos(lower(concat_ws(' ',o.name,o.slug,k.business_name)),lower({search}))>0
            ORDER BY k.submitted_at,o.id LIMIT {Size + 1} OFFSET {offset}
            """,
            r => new VerificationRow(
                r.GetString(0),
                r.GetString(1),
                r.Text(2),
                r.GetInt32(3),
                r.Maybe<DateTimeOffset>(4),
                r.Maybe<DateOnly>(5),
                r.GetBoolean(6)
            ),
            ct
        );
        return new DirectoryPage(view, page, cases.Count > Size, [], cases.Take(Size).ToList(), []);
    }

    private async Task<List<RelayHealth>> RelaysAsync(string search, long offset, CancellationToken ct)
    {
        await using var db = await source.OpenConnectionAsync(ct);
        return await db.QueryAsync(
            $"""
            SELECT o.slug,o.name,b.licence_id,coalesce(b.site,o.name),b.online_orders,b.revoked_at IS NOT NULL,
                b.maintenance_until,b.last_seen_at,b.last_published_at,b.publish_lag_ms,s.status,w.waiting,w.oldest
            FROM relay_box b JOIN org o ON o.id=b.org_id LEFT JOIN subscription s ON s.org_id=o.id
            CROSS JOIN LATERAL (
                SELECT count(*)::int waiting,min(paid_at) oldest FROM online_order
                WHERE org_id=b.org_id AND status='paid' AND relay_acked_at IS NULL
            ) w
            WHERE o.id<>{office.Id} AND strpos(lower(concat_ws(' ',o.name,o.slug,b.site,b.licence_id)),lower({search}))>0
            ORDER BY w.oldest,b.last_seen_at,o.name,b.id LIMIT {Size + 1} OFFSET {offset}
            """,
            r => new RelayHealth(
                r.GetString(0),
                r.GetString(1),
                r.GetGuid(2),
                r.GetString(3),
                r.GetBoolean(4),
                r.GetBoolean(5),
                r.Maybe<DateOnly>(6),
                r.Maybe<DateTimeOffset>(7),
                r.Maybe<DateTimeOffset>(8),
                r.Maybe<int>(9),
                r.Text(10),
                r.GetInt32(11),
                r.Maybe<DateTimeOffset>(12)
            ),
            ct
        );
    }
}
