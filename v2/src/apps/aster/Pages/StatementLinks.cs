using Npgsql;
using Shopper.Persistence;

namespace Shopper.Apps.Aster.Pages;

public sealed record StatementLinkRow(
    Guid Id,
    DateOnly From,
    DateOnly To,
    DateTimeOffset ExpiresAt,
    bool Revoked,
    int ViewCount,
    bool Expired
);

public sealed record StatementLinksPage(Guid Customer, string Name, List<StatementLinkRow> Links, DateOnly Today, bool Available)
    : IInertiaPage
{
    public static string Component => "links";

    internal static async Task<IResult> Handle(
        Guid id,
        HttpContext http,
        NpgsqlDataSource source,
        IConfiguration config,
        CancellationToken ct
    )
    {
        var user = WebUser.Of(http);
        if (user.Branches.Length != 0)
            return Results.Forbid();
        await using var db = await source.OpenConnectionAsync(ct);
        var name = await db.FirstAsync(
            $"SELECT name FROM customer WHERE org_id={user.OrgId} AND id={id}",
            r => r.GetString(0),
            ct
        );
        if (name is null)
            return Results.NotFound();
        var rows = await db.QueryAsync(
            $"""
            SELECT id,period_from,period_to,expires_at,revoked_at IS NOT NULL,view_count,expires_at<=now()
            FROM statement_link WHERE org_id={user.OrgId} AND customer_id={id}
            ORDER BY (revoked_at IS NULL AND expires_at>now()) DESC,created_at DESC,id DESC
            """,
            r => new StatementLinkRow(
                r.GetGuid(0),
                r.GetFieldValue<DateOnly>(1),
                r.GetFieldValue<DateOnly>(2),
                r.Time(3),
                r.GetBoolean(4),
                r.GetInt32(5),
                r.GetBoolean(6)
            ),
            ct
        );
        http.Response.Headers.CacheControl = "private, no-store";
        http.Response.Headers["Referrer-Policy"] = "no-referrer";
        return Render(
            new StatementLinksPage(
                id,
                name,
                rows,
                DateOnly.FromDateTime(DateTime.UtcNow),
                config["SHOPPER_LINK_SECRET"] is { Length: >= 32 }
            )
        );
    }
}
