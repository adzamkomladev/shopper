using Npgsql;
using Shopper.Application.Assets;
using Shopper.Apps.Aster.Setup;
using Shopper.Contracts;

namespace Shopper.Apps.Aster.Registers;

internal static class ReceiptRoutes
{
    public static void MapReceiptUploads(this IEndpointRouteBuilder api)
    {
        api.MapPost("/sync/receipts", IssueAsync);
        api.MapPost("/sync/receipts/{assetId:guid}/confirm", ConfirmAsync);
    }

    private static async Task<IResult> IssueAsync(
        ReceiptFile file,
        HttpContext http,
        NpgsqlDataSource source,
        ReceiptFiles files,
        CancellationToken ct
    )
    {
        var register = await RegisterAuth.RequireAsync(http, source, ct);
        return Results.Json(await files.IssueAsync(register, file, Build.Version, ct), ContractsJson.Default.ReceiptGrant);
    }

    private static async Task<IResult> ConfirmAsync(
        Guid assetId,
        HttpContext http,
        NpgsqlDataSource source,
        ReceiptFiles files,
        CancellationToken ct
    )
    {
        var register = await RegisterAuth.RequireAsync(http, source, ct);
        return Results.Json(await files.ConfirmAsync(register, assetId, Build.Version, ct), ContractsJson.Default.ReceiptLink);
    }
}
