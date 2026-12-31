using Shopper.Application.Platform;
using Shopper.Server.Pages;

namespace Shopper.Apps.Dahlia.Pages;

public sealed record OperatorPage(
    DirectoryPage? Directory,
    TenantFile? File,
    string Search,
    bool MayUpdate,
    bool MayReview,
    bool MayRead
) : IInertiaPage
{
    public static string Component => "operator";
}

internal static class Operators
{
    public static void MapOperators(this IEndpointRouteBuilder pages)
    {
        var platform = pages.MapGroup("/platform").RequireAuthorization().AddEndpointFilter(StaffOnly);
        platform.MapGet("", ListAsync).WithName("platform");
        platform.MapGet("/tenants/{slug}", DetailAsync).WithName("platform.tenant");
        platform.MapPost("/tenants/{slug}/channel", ReleaseAsync).Needs(ConsoleAccess.Update).WithName("platform.channel");
        platform.MapPost("/tenants/{slug}/decision", DecideAsync).Needs(ConsoleAccess.Review).WithName("platform.decide");
        platform.MapPost("/tenants/{slug}/relay", RelayAsync).Needs(ConsoleAccess.Update).WithName("platform.relay");
        platform
            .MapGet("/tenants/{slug}/documents/{id:guid}", DocumentAsync)
            .Needs(ConsoleAccess.Review)
            .WithName("platform.document");
    }

    private static async ValueTask<object?> StaffOnly(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        var user = WebUser.Of(http);
        var access = http.RequestServices.GetRequiredService<ConsoleAccess>();
        http.Response.Headers.CacheControl = "private, no-store";
        if (
            !access.Permitted(user.OrgId, user.Permissions, ConsoleAccess.Read)
            && !access.Permitted(user.OrgId, user.Permissions, ConsoleAccess.Review)
        )
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        return await next(context);
    }

    private static async Task<IResult> ListAsync(
        string? q,
        string? view,
        int? page,
        HttpContext http,
        Queues queues,
        CancellationToken ct
    )
    {
        var grants = WebUser.Of(http).Permissions;
        var review = grants.Contains(ConsoleAccess.Review);
        var read = grants.Contains(ConsoleAccess.Read);
        var search = q?.Trim() ?? "";
        var rows = await queues.ReadAsync(
            view ?? (read ? "shops" : "in_review"),
            search,
            Math.Max(1, page ?? 1),
            review,
            read,
            ct
        );
        return rows is null
            ? Results.StatusCode(StatusCodes.Status403Forbidden)
            : Render(new OperatorPage(rows, null, search, grants.Contains(ConsoleAccess.Update), review, read));
    }

    private static async Task<IResult> DetailAsync(string slug, HttpContext http, Tenants shops, CancellationToken ct)
    {
        var grants = WebUser.Of(http).Permissions;
        var review = grants.Contains(ConsoleAccess.Review);
        var file = await shops.DetailAsync(slug, review, grants.Contains(ConsoleAccess.Read), ct);
        return file is null
            ? Results.NotFound()
            : Render(
                new OperatorPage(
                    null,
                    file,
                    "",
                    grants.Contains(ConsoleAccess.Update),
                    review,
                    grants.Contains(ConsoleAccess.Read)
                )
            );
    }

    private static async Task<IResult> DocumentAsync(
        string slug,
        Guid id,
        int version,
        BusinessReviews reviews,
        CancellationToken ct
    ) =>
        await reviews.DocumentAsync(slug, id, version, ct) is { } document
            ? Results.File(document.Bytes, document.Type, document.Name)
            : Results.NotFound();

    private static async Task<IResult> ReleaseAsync(
        string slug,
        ReleaseForm form,
        HttpContext http,
        Tenants shops,
        CancellationToken ct
    )
    {
        await shops.ReleaseAsync(WebUser.Of(http).Context(), slug, form, ct);
        return Results.Redirect($"/platform/tenants/{slug}");
    }

    private static async Task<IResult> DecideAsync(
        string slug,
        ReviewForm form,
        HttpContext http,
        BusinessReviews reviews,
        CancellationToken ct
    )
    {
        await reviews.DecideAsync(WebUser.Of(http).Context(), slug, form, ct);
        return Results.Redirect($"/platform/tenants/{slug}");
    }

    private static async Task<IResult> RelayAsync(
        string slug,
        RelayForm form,
        HttpContext http,
        Relays relays,
        CancellationToken ct
    )
    {
        await relays.ChangeAsync(WebUser.Of(http).Context(), slug, form, ct);
        return Results.Redirect($"/platform/tenants/{slug}");
    }
}
