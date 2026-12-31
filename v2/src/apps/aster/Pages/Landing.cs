using Npgsql;
using Shopper.Persistence;

namespace Shopper.Apps.Aster.Pages;

public sealed record ListedShop(string Name, string Slug);

public sealed record LandingPage(List<ListedShop> Shops) : IInertiaPage
{
    public static string Component => "landing";

    internal static async Task<IResult> ShowAsync(NpgsqlDataSource source, CancellationToken ct)
    {
        await using var db = await source.OpenConnectionAsync(ct);
        var shops = await db.QueryAsync(
            $"""
            SELECT o.name, o.slug FROM org o
            WHERE EXISTS (SELECT FROM catalogue_public p WHERE p.org_id = o.id)
            ORDER BY o.name, o.slug
            """,
            r => new ListedShop(r.GetString(0), r.GetString(1)),
            ct
        );
        return Render(new LandingPage(shops));
    }
}
