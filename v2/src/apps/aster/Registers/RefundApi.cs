using Npgsql;
using Shopper.Application.Refunds;
using Shopper.Contracts;
using Shopper.Domain;
using Shopper.Domain.Refunds;

namespace Shopper.Apps.Aster.Registers;

/// <summary>Refunds from a till, and its look at a sale another register made.</summary>
internal static class RefundApi
{
    public static void MapRefunds(this RouteGroupBuilder api)
    {
        api.MapPost("/sync/refunds", AcceptAsync);
        api.MapGet("/sync/sales/lookup", LookupAsync);
    }

    /// <summary>A refusal here is final for the till, so it answers 200 with the reason. Anything else is tried again.</summary>
    private static async Task<IResult> AcceptAsync(
        RefundUpload upload,
        HttpContext http,
        RefundAcceptance refunds,
        NpgsqlDataSource source,
        CancellationToken ct
    )
    {
        var register = await RegisterAuth.RequireAsync(http, source, ct, upload);
        var (accepted, rejected) = await Uploads.DecideAsync(() =>
            refunds.AcceptAsync(register, RefundEvents.Decode(upload.Refund), upload.Proof, ct, upload.Restored)
        );
        return Results.Json(new RefundReply(upload.RequestId, accepted, rejected), ContractsJson.Default.RefundReply);
    }

    private static async Task<IResult> LookupAsync(
        string receipt,
        HttpContext http,
        NpgsqlDataSource source,
        CancellationToken ct
    )
    {
        var register = await RegisterAuth.RequireAsync(http, source, ct);
        await using var db = await source.OpenConnectionAsync(ct);
        var sold = await RefundLookup.ByReceiptAsync(db, register.OrgId, register.StoreId, receipt.Trim(), ct)
            ?? throw new RuleException("NOT_FOUND", "Sale not found");
        return Results.Json(sold, ContractsJson.Default.SoldSale);
    }
}
