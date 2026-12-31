using System.Text;
using Npgsql;
using Shopper.Application.Billing;
using Shopper.Persistence;

namespace Shopper.Apps.Aster.Pages;

public sealed record LicencePage(string Shop, bool Available, Purchase? Purchase, bool Checking) : IInertiaPage
{
    public static string Component => "billing/licence";
}

public sealed record ActivationForm(string? Request);

internal static class LicenceRoutes
{
    private const string Path = "/billing/licence";

    public static void MapLicences(this IEndpointRouteBuilder pages)
    {
        pages.MapGet(Path, ReadAsync).Needs(LicenceSales.Permission).WithName("licence");
        pages.MapPost(Path + "/purchases", OpenAsync).Needs(LicenceSales.Permission).WithName("licence.buy");
        pages.MapPost(Path + "/issue", IssueAsync).Needs(LicenceSales.Permission).WithName("licence.issue");
        pages.MapGet(Path + "/download", DownloadAsync).Needs(LicenceSales.Permission).WithName("licence.download");
    }

    private static async Task<IResult> ReadAsync(
        HttpContext http,
        string? reference,
        LicenceSales sales,
        NpgsqlDataSource source,
        CancellationToken ct
    )
    {
        http.Response.Headers.CacheControl = "private, no-store";
        var user = WebUser.Of(http);
        await using var db = await source.OpenConnectionAsync(ct);
        var shop = await db.FirstAsync($"SELECT name FROM org WHERE id={user.OrgId} AND mode='relay'", r => r.GetString(0), ct);
        if (shop is null)
            return Results.NotFound();
        var checking = Guid.TryParseExact(reference, "D", out var id);
        if (checking)
        {
            try
            {
                await sales.VerifyAsync(user.Context(), id, ct);
            }
            catch (Exception ex) when (ex is HttpRequestException || (ex is TaskCanceledException && !ct.IsCancellationRequested))
            {
                // Pending is the only safe answer. The signed webhook can still confirm payment.
            }
        }
        return Render(new LicencePage(shop, sales.Available, await sales.ReadAsync(user.OrgId, ct), checking));
    }

    private static async Task<IResult> OpenAsync(BoxOptions form, HttpContext http, LicenceSales sales, CancellationToken ct)
    {
        await sales.OpenAsync(WebUser.Of(http).Context(), form, ct);
        return Results.Redirect(Path);
    }

    private static async Task<IResult> IssueAsync(
        ActivationForm form,
        HttpContext http,
        Activations activations,
        CancellationToken ct
    )
    {
        await activations.IssueAsync(WebUser.Of(http).Context(), form.Request, ct);
        return Results.Redirect(Path);
    }

    private static async Task<IResult> DownloadAsync(HttpContext http, Activations activations, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "private, no-store";
        return await activations.DownloadAsync(WebUser.Of(http).OrgId, ct) is { } document
            ? Results.File(Encoding.UTF8.GetBytes(document), "application/json", "shopper.licence.json")
            : Results.NotFound();
    }
}
