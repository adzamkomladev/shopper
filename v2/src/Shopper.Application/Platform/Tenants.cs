using System.Text.Json.Nodes;
using Npgsql;
using Shopper.Domain;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Platform;

public sealed record TenantRow(
    string Slug,
    string Name,
    string Mode,
    string Channel,
    string? Review,
    string? Progress,
    int Branches,
    int Devices
);

public sealed record RelayRow(
    Guid Licence,
    string Site,
    string? Until,
    bool Enrolled,
    bool Active,
    bool Online,
    DateTimeOffset? LastSeen,
    long? Lag,
    bool Movable
);

public sealed record TenantPerson(string Name, string Email, string Role, bool Owner, bool Active);

public sealed record TenantFile(
    TenantRow Shop,
    List<TenantPerson> Team,
    List<RelayRow> Boxes,
    ReviewFile? Review,
    Support? Support
);

public sealed record ReleaseForm(string? Channel);

public sealed class Tenants(NpgsqlDataSource source, ConsoleAccess access, PlatformOffice office, BusinessReviews reviews)
{
    internal async Task<List<TenantRow>> ListAsync(string search, bool reviewer, long offset, CancellationToken ct)
    {
        await using var db = await source.OpenConnectionAsync(ct);
        return await RowsAsync(db, search, null, reviewer, true, offset, ct);
    }

    public async Task<TenantFile?> DetailAsync(string slug, bool reviewer, bool reader, CancellationToken ct)
    {
        var org = await access.FindAsync(slug, ct);
        if (org == Guid.Empty)
            return null;
        await using var db = await source.OpenConnectionAsync(ct);
        if (await RowsAsync(db, null, slug, reviewer, reader, 0, ct) is not [var shop])
            return null;
        List<TenantPerson> people = reader
            ? await db.QueryAsync(
                $"""
                SELECT u.name,u.email,r.name,r.protected_owner,m.deactivated_at IS NULL FROM member m JOIN "user" u ON u.org_id=m.org_id AND u.id=m.user_id
                JOIN role r ON r.org_id=m.org_id AND r.id=m.role_id WHERE m.org_id={org} ORDER BY r.protected_owner DESC,u.name,m.id LIMIT 500
                """,
                r => new TenantPerson(r.GetString(0), r.GetString(1), r.GetString(2), r.GetBoolean(3), r.GetBoolean(4)),
                ct
            )
            : [];
        List<RelayRow> boxes = reader
            ? await db.QueryAsync(
                $"""
                SELECT coalesce(p.licence_id,b.licence_id),coalesce(b.site,p.licence->>'site',{shop.Name}),
                coalesce(b.maintenance_until::text,p.licence->>'maintenanceUntil'),b.id IS NOT NULL,b.revoked_at IS NULL,
                coalesce(b.online_orders,false),b.last_seen_at,b.publish_lag_ms::bigint,
                p.licence IS NOT NULL AND p.status='paid' AND p.kind='licence'
                FROM licence_purchase p FULL JOIN relay_box b ON b.org_id=p.org_id AND b.licence_id=p.licence_id
                WHERE coalesce(p.org_id,b.org_id)={org} AND coalesce(p.licence_id,b.licence_id) IS NOT NULL
                ORDER BY coalesce(p.created_at,b.created_at) DESC LIMIT 100
                """,
                r => new RelayRow(
                    r.GetGuid(0),
                    r.GetString(1),
                    r.Text(2),
                    r.GetBoolean(3),
                    r.GetBoolean(4),
                    r.GetBoolean(5),
                    r.Maybe<DateTimeOffset>(6),
                    r.Maybe<long>(7),
                    r.GetBoolean(8)
                ),
                ct
            )
            : [];
        return new TenantFile(
            shop,
            people,
            boxes,
            reviewer ? await reviews.ReadAsync(db, org, ct) : null,
            reader ? await Support.ReadAsync(db, org, ct) : null
        );
    }

    public Task ReleaseAsync(CommandContext staff, string slug, ReleaseForm form, CancellationToken ct) =>
        access.ChangeAsync(
            staff,
            slug,
            ConsoleAccess.Update,
            "tenant.channel",
            "platform.tenant.channel",
            async scope =>
            {
                if (form.Channel is not ("pilot" or "stable"))
                    throw new RuleException("INVALID_CHANNEL", "Choose the stable or pilot release channel.");
                await scope.Db.ExecuteAsync($"UPDATE org SET update_channel={form.Channel} WHERE id={scope.OrgId}", ct);
                return new JsonObject { ["channel"] = form.Channel };
            },
            ct
        );

    private Task<List<TenantRow>> RowsAsync(
        NpgsqlConnection db,
        string? search,
        string? slug,
        bool reviewer,
        bool reader,
        long offset,
        CancellationToken ct
    ) =>
        db.QueryAsync(
            $"""
            SELECT o.slug,o.name,o.mode,o.update_channel,CASE WHEN {reviewer} THEN k.status END,s.status,
              (SELECT count(*)::int FROM branch WHERE org_id=o.id),(SELECT count(*)::int FROM device WHERE org_id=o.id)
            FROM org o LEFT JOIN kyb_case k ON k.org_id=o.id LEFT JOIN onboarding s ON s.org_id=o.id
            WHERE o.id<>{office.Id} AND ({reader} OR k.status IN ('in_review','checks_failed','approved','expired','rejected')) AND ({slug}::text IS NULL OR o.slug={slug})
              AND strpos(lower(o.name||' '||o.slug),lower({search?.Trim() ?? ""}))>0
            ORDER BY o.created_at DESC,o.id LIMIT {Queues.Size + 1} OFFSET {offset}
            """,
            r => new TenantRow(
                r.GetString(0),
                r.GetString(1),
                r.GetString(2),
                r.GetString(3),
                r.Text(4),
                r.Text(5),
                r.GetInt32(6),
                r.GetInt32(7)
            ),
            ct
        );
}
