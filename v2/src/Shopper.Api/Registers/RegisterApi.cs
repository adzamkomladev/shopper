using Npgsql;
using Shopper.Api.Setup;
using Shopper.Application.Access;
using Shopper.Application.Catalogue;
using Shopper.Application.Changes;
using Shopper.Application.Registers;
using Shopper.Application.Sales;
using Shopper.Application.Stock;
using Shopper.Contracts;
using Shopper.Domain;
using Shopper.Domain.Access;
using Shopper.Persistence;

namespace Shopper.Api.Registers;

/// <summary>What a native till calls. Paths and shapes are v1's, so its queued sales arrive unchanged.</summary>
internal static class RegisterApi
{
    private const long LargestBody = 1024 * 1024;

    public static void MapRegisterApi(this WebApplication app)
    {
        app.MapGet("/health", HealthAsync);
        var api = app.MapGroup("/api").AddEndpointFilter(ApiErrors.HandleAsync).WithMetadata(new RequestSize(LargestBody));
        api.MapGet("/shop", ShopAsync);
        api.MapPost("/devices/enroll", EnrollAsync);
        api.MapGet("/devices/staff", StaffAsync);
        api.MapPost("/cashiers/login", LoginAsync).RequireRateLimiting(Services.SignInLimit);
        api.MapPost("/prices/{productId:guid}", SetPriceAsync);
        api.MapSync();
        api.MapReceiptUploads();
        api.MapPost("/sync/stock", StockAsync);
        api.MapCustomers();
        api.MapPayments();
        api.MapRefunds();
        api.MapShifts();
        api.MapApprovals(app);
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
    private static async Task<IResult> HealthAsync(NpgsqlDataSource source, CancellationToken ct)
    {
        await using var db = await source.OpenConnectionAsync(ct);
        await db.FirstAsync($"SELECT 1", r => r.GetInt32(0), ct);
        return Results.Text($"ok {Build.Version}");
    }

    /// <summary>Public: a till being set up asks which shop this address serves.</summary>
    private static async Task<IResult> ShopAsync(NpgsqlDataSource source, CancellationToken ct)
    {
        await using var db = await source.OpenConnectionAsync(ct);
        var shop = await db.FirstAsync(
            $"SELECT id, name FROM org ORDER BY id LIMIT 1",
            r => new ShopResponse(r.GetGuid(0), r.GetString(1), Build.Version, Protocol.Version),
            ct
        );
        return shop is null
            ? throw new RuleException("NO_SHOP", "This server has no shop yet.")
            : Results.Json(shop, ContractsJson.Default.ShopResponse);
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
