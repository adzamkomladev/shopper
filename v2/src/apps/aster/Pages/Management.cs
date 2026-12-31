using Shopper.Application.Archives;
using Shopper.Application.Management;
using Shopper.Contracts;

namespace Shopper.Apps.Aster.Pages;

public sealed record ManagementPage(DeskView Desk, int Page) : IInertiaPage
{
    public static string Component => "manage";
}

internal static class ManagementRoutes
{
    public static void MapManagementPages(this IEndpointRouteBuilder pages)
    {
        pages
            .MapGet("/manage/exports/{job:guid}", DownloadAsync)
            .Needs("export.run")
            .AddEndpointFilter(Registers.ApiErrors.HandleAsync);
        pages
            .MapPost("/manage/kyb/upload", UploadAsync)
            .Needs("org.kyb.submit")
            .AddEndpointFilter(Registers.ApiErrors.HandleAsync);
        pages.MapGet("/manage", ReadAsync).RequireAuthorization().WithName("manage");
        pages.MapPost("/manage", SubmitAsync).RequireAuthorization().WithName("manage.save");
    }

    private static async Task<IResult> DownloadAsync(Guid job, HttpContext http, ArchiveDownload download, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "private, no-store";
        var bytes = await download.ReadAsync(WebUser.Of(http).Context(), job, ct);
        return Results.File(bytes, "application/zip", $"shopper-{job}.shopper");
    }

    private static async Task<IResult> UploadAsync(KybUpload upload, HttpContext http, ManagementDesk desk, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "private, no-store";
        var grant = await desk.IssueKybAsync(WebUser.Of(http).Context(), upload, ct);
        return Results.Json(grant, ContractsJson.Default.KybGrant);
    }

    private static async Task<IResult> ReadAsync(
        string? section,
        string? search,
        string? day,
        int? page,
        int? days,
        HttpContext http,
        ManagementDesk desk,
        CancellationToken ct
    )
    {
        http.Response.Headers.CacheControl = "private, no-store";
        var view = await desk.ReadAsync(WebUser.Of(http).Context(), section, search, day, page, ct, days);
        return Render(new ManagementPage(view, page ?? 0));
    }

    private static async Task<IResult> SubmitAsync(DeskEdit edit, HttpContext http, ManagementDesk desk, CancellationToken ct)
    {
        var result = await desk.SubmitAsync(WebUser.Of(http).Context(), edit, ct);
        if (result.Preview is { } preview)
            return Back("/manage").WithFlash("importPreview", preview).WithFlash("importMessage", result.Message);
        if (edit.Section == "integrity")
            return Back("/manage").WithFlash("managementResult", result.Message);
        if (result.Url is null)
            return Back("/manage");
        if (!http.Request.Headers.ContainsKey("X-Inertia"))
            return Results.Redirect(result.Url);
        http.Response.Headers["X-Inertia-Location"] = result.Url;
        return Results.StatusCode(StatusCodes.Status409Conflict);
    }
}
