using System.Text.Json.Nodes;
using Npgsql;
using Shopper.Application.Access;
using Shopper.Application.Catalogue;
using Shopper.Application.Changes;
using Shopper.Application.Registers;
using Shopper.Application.Sales;
using Shopper.Application.Stock;
using Shopper.Application.Verification;
using Shopper.Contracts;
using Shopper.Domain;
using Shopper.Domain.Access;
using Shopper.Persistence;
using Shopper.Server.Setup;

namespace Shopper.Server.Registers;

/// <summary>What a native till calls. Paths and shapes are v1's, so its queued sales arrive unchanged.</summary>
public static class RegisterApi
{
    private const long LargestBody = 1024 * 1024;

    public static void MapRegisterApi(this WebApplication app)
    {
        var api = app.MapGroup("/api").AddEndpointFilter(ApiErrors.HandleAsync).WithMetadata(new RequestSize(LargestBody));
        api.MapGet("/shop", ShopAsync).RequireRateLimiting(Services.SignInLimit);
        api.MapGet("/orgs/{slug}", LegacyShopAsync).RequireRateLimiting(Services.SignInLimit);
        api.MapPost("/devices/enroll", EnrollAsync);
        api.MapPost("/devices/relocate", RelocateAsync).RequireRateLimiting(Services.SignInLimit);
        api.MapGet("/devices/staff", StaffAsync);
        api.MapPost("/cashiers/login", LoginAsync).RequireRateLimiting(Services.SignInLimit);
        api.MapPost("/prices/{productId:guid}", SetPriceAsync);
        api.MapPost("/licence/confirmations", LicenceCheck.HandleAsync).RequireRateLimiting(Services.OrderLimit);
        api.MapManagement();
        api.MapSync();
        api.MapReceiptUploads();
        api.MapPost("/sync/stock", StockAsync);
        api.MapCustomers();
        api.MapPayments();
        api.MapRefunds();
        api.MapShifts();
        api.MapApprovals();
    }

    private static async Task<IResult> StockAsync(
        StockUpload upload,
        HttpContext http,
        StockAcceptance stock,
        NpgsqlDataSource source,
        CancellationToken ct
    )
    {
        var register = await RegisterAuth.RequireAsync(http, source, ct, upload);
        var (accepted, rejected) = await Uploads.DecideAsync(() => stock.AcceptAsync(register, upload, Build.Version, ct));
        return Results.Json(new StockReply(upload.RequestId, accepted, rejected), ContractsJson.Default.StockReply);
    }

    /// <summary>Ready means the database answers, not only that the process is up.</summary>
    internal static async Task<IResult> HealthAsync(NpgsqlDataSource source, CancellationToken ct)
    {
        await using var db = await source.OpenConnectionAsync(ct);
        await db.FirstAsync($"SELECT 1", r => r.GetInt32(0), ct);
        return Results.Text($"ok {Build.Version}");
    }

    /// <summary>Public: a till being set up asks which shop this address serves.</summary>
    private static async Task<IResult> ShopAsync(string? slug, ServerMode mode, NpgsqlDataSource source, CancellationToken ct)
    {
        var hosted = mode.Role == HostRole.Api;
        if (hosted && string.IsNullOrWhiteSpace(slug))
            throw new RuleException("MALFORMED", "Enter the shop’s full address as shown beside the till code.");
        var shop = await FindShopAsync(source, slug, hosted, ct);
        return shop is null
            ? throw new RuleException("NO_SHOP", slug is null ? "This server has no shop yet." : "That shop was not found.")
            : Results.Json(shop, ContractsJson.Default.ShopResponse);
    }

    /// <summary>The installed v1 host resolves the printed shop code before redeeming its single-use enrolment code.</summary>
    private static async Task<IResult> LegacyShopAsync(
        string slug,
        string? optional,
        NpgsqlDataSource source,
        PublicSite site,
        CancellationToken ct
    )
    {
        var current = slug == "current";
        var hosted = site.Hosted;
        if (current && hosted && optional == "1")
            return Results.Text("null", "application/json");
        var shop = current && hosted ? null : await FindShopAsync(source, current ? null : slug, hosted, ct);
        return shop is null
            ? Results.Json<JsonNode>(
                new JsonObject { ["error"] = "Record not found" },
                DomainJson.Default.JsonNode,
                statusCode: 404
            )
            : Results.Json<JsonNode>(
                new JsonObject { ["id"] = shop.OrgId.ToString(), ["name"] = shop.Name },
                DomainJson.Default.JsonNode
            );
    }

    private static async Task<ShopResponse?> FindShopAsync(
        NpgsqlDataSource source,
        string? slug,
        bool hosted,
        CancellationToken ct
    )
    {
        await using var db = await source.OpenConnectionAsync(ct);
        return await db.FirstAsync(
            $"""
            SELECT id, name FROM org
            WHERE ({slug is null} OR slug={slug?.Trim().ToLowerInvariant() ?? ""})
              AND ({hosted} OR id=(SELECT id FROM org ORDER BY id LIMIT 1))
            """,
            r => new ShopResponse(r.GetGuid(0), r.GetString(1), Build.Version, Protocol.Version),
            ct
        );
    }

    private static async Task<IResult> EnrollAsync(EnrollRequest request, Enrollment enrollment, CancellationToken ct)
    {
        if (request.Name.Trim() is not { Length: > 0 and <= 60 } || request.Code.Length != 6)
            throw new RuleException("MALFORMED", "Name the till and enter the six digits.");
        var (register, refused, status) = await enrollment.ConsumeAsync(request, Build.Version, browser: false, ct);
        return register is null
            ? Results.Json(refused!, ContractsJson.Default.ErrorResponse, statusCode: status)
            : Results.Json(register, ContractsJson.Default.EnrollResponse, statusCode: status);
    }

    private static async Task<IResult> RelocateAsync(RelocateRequest request, Relocation relocation, CancellationToken ct) =>
        Results.Json(
            await relocation.ClaimAsync(request, Build.Version, ct),
            ContractsJson.Default.EnrollResponse,
            statusCode: 201
        );

    private static async Task<IResult> StaffAsync(HttpContext http, NpgsqlDataSource source, CancellationToken ct)
    {
        var register = await RegisterAuth.RequireAsync(http, source, ct);
        await using var db = await source.OpenConnectionAsync(ct);
        return Results.Json(await CashierLogin.StaffAsync(db, register, ct), ContractsJson.Default.StaffResponse);
    }

    private static async Task<IResult> LoginAsync(
        LoginRequest request,
        CashierLogin login,
        NpgsqlDataSource source,
        CancellationToken ct
    )
    {
        await using var db = await source.OpenConnectionAsync(ct);
        var register = await RegisterScope.ResolveAsync(db, request.DeviceId, request.DeviceToken, ct)
            ?? throw new RuleException("INVALID_DEVICE", "This register is not enrolled here.");
        await db.CloseAsync();
        var (session, refused) = await login.SignInAsync(register, request, Build.Version, ct);
        return session is null
            ? Results.Json(
                new ErrorResponse(refused!.Message, "SIGN_IN", refused.LockedUntil),
                ContractsJson.Default.ErrorResponse,
                statusCode: refused.Status
            )
            : Results.Json(session, ContractsJson.Default.LoginResponse);
    }

    private static async Task<IResult> SetPriceAsync(
        Guid productId,
        SetPriceRequest request,
        HttpContext http,
        Prices prices,
        NpgsqlDataSource source,
        CancellationToken ct
    )
    {
        var register = await RegisterAuth.RequireAsync(http, source, ct);
        var proof = RegisterAuth.ProofOf(http);
        var context = await RegisterSessions.RequireAsync(source, register, proof, Permissions.WriteProducts, Build.Version, ct);
        return Results.Json(await prices.SetAsync(context, productId, request, ct), ContractsJson.Default.SetPriceResponse);
    }
}
