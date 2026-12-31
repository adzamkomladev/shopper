using System.Text.Json.Nodes;
using Npgsql;
using Shopper.Application.Access;
using Shopper.Application.Changes;
using Shopper.Application.Fiscal;
using Shopper.Application.Registers;
using Shopper.Application.Sales;
using Shopper.Apps.Aster.Setup;
using Shopper.Contracts;
using Shopper.Domain;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Apps.Aster.Registers;

/// <summary>How a till catches up: its queued sales go up, catalogue changes come down.</summary>
internal static class SyncApi
{
    public static void MapSync(this RouteGroupBuilder api)
    {
        api.MapPost("/sync/handshake", HandshakeAsync);
        api.MapPost("/sync/push", PushAsync);
        api.MapPost("/sync/sessions", AdoptAsync);
        api.MapGet("/sync/changes", ChangesAsync);
        api.MapGet("/sync/snapshot", SnapshotAsync);
        api.MapPost("/sync/snapshot/signatures", SignaturesAsync);
        api.MapGet("/sync/approvers", ApproversAsync);
    }

    private static async Task<IResult> SignaturesAsync(
        SignaturesRequest asked,
        HttpContext http,
        NpgsqlDataSource source,
        CancellationToken ct
    )
    {
        var register = await RegisterAuth.RequireAsync(http, source, ct);
        return Results.Json(await FiscalMarks.ForAsync(source, register, asked, ct), ContractsJson.Default.SignaturesReply);
    }

    private static async Task<IResult> AdoptAsync(
        SessionUpload upload,
        HttpContext http,
        OfflineSessions sessions,
        NpgsqlDataSource source,
        CancellationToken ct
    )
    {
        var register = await RegisterAuth.RequireAsync(http, source, ct);
        var adopted = await sessions.BringAsync(register, upload, Build.Version, ct);
        return Results.Json(new SessionReply(adopted), ContractsJson.Default.SessionReply);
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
        await using var db = await source.OpenConnectionAsync(ct);
        if (await Departure.ReadAsync(db, register.OrgId, register.DeviceId, ct) is { } moved)
        {
            var reply = new JsonObject
            {
                ["requestId"] = request.RequestId.ToString(),
                ["appVersion"] = Build.Version,
                ["protocol"] = request.Protocol,
                ["serverTime"] = IsoTime.Format(DateTimeOffset.UtcNow),
            };
            if (moved.Message is { } message)
                reply["relocation"] = JsonNode.Parse(message);
            return Results.Json(reply, DomainJson.Default.JsonNode);
        }
        await db.CloseAsync();
        var allocation = await receipts.IssueAsync(register, request.ReceiptLastUsed, request.AppVersion, ct);
        await db.OpenAsync(ct);
        // A restore can lose any queue independently. A customer created through a sale also counts
        // because the later customer upload acknowledges that same creation without another audit.
        var held = await db.FirstAsync(
            $"""
            SELECT (SELECT count(*) FROM sale WHERE org_id = {register.OrgId} AND device_id = {register.DeviceId}),
              (SELECT count(*) FROM stock_document WHERE org_id = {register.OrgId} AND device_id = {register.DeviceId}),
              (SELECT count(*) FROM refund WHERE org_id = {register.OrgId} AND device_id = {register.DeviceId}),
              count(*) FILTER (WHERE command = 'customer.payment'),
              count(*) FILTER (WHERE command IN ('customer.till.update', 'customer.till.create', 'customer.sale.create')),
              (SELECT count(*) FROM shift WHERE org_id = {register.OrgId} AND device_id = {register.DeviceId})
            FROM audit_log WHERE org_id = {register.OrgId} AND device_id = {register.DeviceId}
            """,
            r =>
                (
                    Sales: r.GetInt64(0),
                    Stock: r.GetInt64(1),
                    Refunds: r.GetInt64(2),
                    Payments: r.GetInt64(3),
                    Customers: r.GetInt64(4),
                    Shifts: r.GetInt64(5)
                ),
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
                held.Stock,
                held.Refunds,
                held.Payments,
                held.Customers,
                held.Shifts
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
        CheckClient(http);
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
        CheckClient(http);
        return Results.Json(
            await Snapshots.BuildAsync(source, register.OrgId, register.StoreId, ct),
            ContractsJson.Default.SnapshotResponse
        );
    }

    // Older v2 clients omit the header. Their signed handshake still negotiates the protocol.
    private static void CheckClient(HttpContext http)
    {
        if (http.Request.Headers.TryGetValue(Protocol.Header, out var value))
            RequireProtocol(int.TryParse(value, out var version) ? version : -1);
    }

    private static void RequireProtocol(int protocol)
    {
        if (protocol != Protocol.Version)
            throw new RuleException("PROTOCOL", "This till and this server are different versions. Update the older one.");
    }
}
