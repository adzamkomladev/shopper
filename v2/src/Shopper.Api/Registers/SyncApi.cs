using Npgsql;
using Shopper.Api.Setup;
using Shopper.Application.Changes;
using Shopper.Application.Registers;
using Shopper.Application.Sales;
using Shopper.Contracts;
using Shopper.Domain;
using Shopper.Persistence;

namespace Shopper.Api.Registers;

/// <summary>How a till catches up: its queued sales go up, catalogue changes come down.</summary>
internal static class SyncApi
{
    public static void MapSync(this RouteGroupBuilder api)
    {
        api.MapPost("/sync/handshake", HandshakeAsync);
        api.MapPost("/sync/push", PushAsync);
        api.MapGet("/sync/changes", ChangesAsync);
        api.MapGet("/sync/snapshot", SnapshotAsync);
        api.MapGet("/sync/approvers", ApproversAsync);
    }

    private static async Task<IResult> HandshakeAsync(
        HandshakeRequest request,
        HttpContext http,
        ReceiptBlocks receipts,
        NpgsqlDataSource source,
        CancellationToken ct
    )
    {
        var register = await RegisterAuth.RequireAsync(http, source, ct);
        RequireProtocol(request.Protocol);
        var allocation = await receipts.IssueAsync(register, request.ReceiptLastUsed, request.AppVersion, ct);
        await using var db = await source.OpenConnectionAsync(ct);
        // A backup can lose stock documents even when it contains every sale.
        var held = await db.FirstAsync(
            $"""
            SELECT (SELECT count(*) FROM sale WHERE org_id = {register.OrgId} AND device_id = {register.DeviceId}),
              (SELECT count(*) FROM stock_document WHERE org_id = {register.OrgId} AND device_id = {register.DeviceId})
            """,
            r => (Sales: r.GetInt64(0), Stock: r.GetInt64(1)),
            ct
        );
        return Results.Json(
            new HandshakeResponse(
                request.RequestId,
                Build.Version,
                request.Protocol,
                DateTimeOffset.UtcNow,
                allocation,
                held.Sales,
                held.Stock
            ),
            ContractsJson.Default.HandshakeResponse
        );
    }

    private static async Task<IResult> PushAsync(
        PushRequest request,
        HttpContext http,
        SaleUpload upload,
        NpgsqlDataSource source,
        CancellationToken ct
    )
    {
        var register = await RegisterAuth.RequireAsync(http, source, ct);
        RequireProtocol(request.Protocol);
        return Results.Json(await upload.AcceptAsync(register, request, Build.Version, ct), ContractsJson.Default.PushResponse);
    }

    private static async Task<IResult> ChangesAsync(
        long cursor,
        bool? bootstrapped,
        int? limit,
        HttpContext http,
        NpgsqlDataSource source,
        CancellationToken ct
    )
    {
        var register = await RegisterAuth.RequireAsync(http, source, ct);
        var size = Math.Clamp(limit ?? ChangeFeed.LargestPage, 1, ChangeFeed.LargestPage);
        var page = await ChangeFeed.PullAsync(source, register.OrgId, register.StoreId, cursor, size, bootstrapped ?? false, ct);
        return Results.Json(page, ContractsJson.Default.PullResponse);
    }

    /// <summary>PIN hashes, so only a register with its own credential may ask, and it keeps them encrypted.</summary>
    private static async Task<IResult> ApproversAsync(HttpContext http, NpgsqlDataSource source, CancellationToken ct)
    {
        var register = await RegisterAuth.RequireAsync(http, source, ct);
        await using var db = await source.OpenConnectionAsync(ct);
        return Results.Json(await Approvers.AtAsync(db, register, ct), ContractsJson.Default.ApproverList);
    }

    private static async Task<IResult> SnapshotAsync(HttpContext http, NpgsqlDataSource source, CancellationToken ct)
    {
        var register = await RegisterAuth.RequireAsync(http, source, ct);
        return Results.Json(
            await Snapshots.BuildAsync(source, register.OrgId, register.StoreId, ct),
            ContractsJson.Default.SnapshotResponse
        );
    }

    private static void RequireProtocol(int protocol)
    {
        if (protocol != Protocol.Version)
            throw new RuleException("PROTOCOL", "This till and this server are different versions. Update the older one.");
    }
}
