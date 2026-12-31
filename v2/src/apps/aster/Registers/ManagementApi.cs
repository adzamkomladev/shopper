using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using Npgsql;
using Shopper.Application.Access;
using Shopper.Application.Archives;
using Shopper.Application.Management;
using Shopper.Application.Registers;
using Shopper.Application.Verification;
using Shopper.Apps.Aster.Setup;
using Shopper.Contracts;
using Shopper.Domain;
using Shopper.Persistence.Commands;

namespace Shopper.Apps.Aster.Registers;

internal static class ManagementApi
{
    public static void MapManagement(this RouteGroupBuilder api)
    {
        api.MapGet("/manage/exports/{job:guid}", DownloadAsync);
        api.MapPost("/manage/login", LoginAsync).RequireRateLimiting(Services.SignInLimit);
        api.MapPost("/manage/kyb/upload", UploadAsync);
        api.MapGet("/manage", ReadAsync);
        api.MapPost("/manage", ChangeAsync);
    }

    private static async Task<IResult> DownloadAsync(
        Guid job,
        HttpContext http,
        ArchiveDownload download,
        NpgsqlDataSource source,
        CancellationToken ct
    )
    {
        http.Response.Headers.CacheControl = "private, no-store";
        var bytes = await download.ReadAsync(await ResolveAsync(http, source, ct), job, ct);
        return Results.File(bytes, "application/zip", $"shopper-{job}.shopper");
    }

    private static async Task<IResult> UploadAsync(
        KybUpload upload,
        HttpContext http,
        NpgsqlDataSource source,
        ManagementDesk desk,
        CancellationToken ct
    )
    {
        var grant = await desk.IssueKybAsync(await ResolveAsync(http, source, ct), upload, ct);
        return Results.Json(grant, ContractsJson.Default.KybGrant);
    }

    private static async Task<IResult> LoginAsync(
        DeskCredentials credentials,
        WebSignIn signIn,
        HttpContext http,
        PublicSite site,
        CancellationToken ct
    )
    {
        if (site.Origin is not null && string.IsNullOrWhiteSpace(credentials.ShopCode))
            throw new RuleException("MALFORMED", "Enter your shop code.");
        var (who, refused) = await signIn.SignInAsync(credentials.Email, credentials.Password, ct, credentials.ShopCode);
        if (who is null)
            return Results.Json(
                new ErrorResponse(refused!.Message, "SIGN_IN", refused.LockedUntil),
                ContractsJson.Default.ErrorResponse,
                statusCode: refused.Status
            );
        var token = Seal(http).Protect($"{who.OrgId:D}/{who.UserId:D}", TimeSpan.FromHours(8));
        http.Response.Headers.CacheControl = "private, no-store";
        return Results.Json(new DeskLogin(who.Name, token), ContractsJson.Default.DeskLogin);
    }

    private static async Task<IResult> ReadAsync(
        string? section,
        string? search,
        string? day,
        int? page,
        int? days,
        HttpContext http,
        NpgsqlDataSource source,
        ManagementDesk desk,
        CancellationToken ct
    )
    {
        var context = await ResolveAsync(http, source, ct);
        return Results.Json(await desk.ReadAsync(context, section, search, day, page, ct, days), ContractsJson.Default.DeskView);
    }

    private static async Task<IResult> ChangeAsync(
        DeskEdit edit,
        HttpContext http,
        NpgsqlDataSource source,
        ManagementDesk desk,
        CancellationToken ct
    )
    {
        var context = await ResolveAsync(http, source, ct);
        return Results.Json(await desk.SubmitAsync(context, edit, ct), ContractsJson.Default.DeskResult);
    }

    private static async Task<CommandContext> ResolveAsync(HttpContext http, NpgsqlDataSource source, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "private, no-store";
        var proof = RegisterAuth.ProofOf(http);
        if (http.Request.Headers.ContainsKey(Protocol.DeviceHeader))
        {
            var register = await RegisterAuth.RequireAsync(http, source, ct);
            return await RegisterSessions.RequireAsync(source, register, proof, null, Build.Version, ct, true);
        }
        try
        {
            if (Seal(http).Unprotect(proof).Split('/') is [var org, var user])
                return new CommandContext(Guid.Parse(org), Build.Version) { ActorId = Guid.Parse(user) };
        }
        catch (CryptographicException)
        {
            // Expired or intended for a different purpose.
        }
        throw new RuleException("INVALID_SESSION", "Sign in to management again.");
    }

    private static ITimeLimitedDataProtector Seal(HttpContext http) =>
        http
            .RequestServices.GetRequiredService<IDataProtectionProvider>()
            .CreateProtector("Shopper.Management")
            .ToTimeLimitedDataProtector();
}
