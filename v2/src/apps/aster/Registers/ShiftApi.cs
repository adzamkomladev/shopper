using Npgsql;
using Shopper.Application.Shifts;
using Shopper.Apps.Aster.Setup;
using Shopper.Contracts;

namespace Shopper.Apps.Aster.Registers;

/// <summary>Closed shifts from a till. A refusal is final for the till, so it answers 200 with the reason.</summary>
internal static class ShiftApi
{
    public static void MapShifts(this RouteGroupBuilder api) => api.MapPost("/sync/shifts", AcceptAsync);

    private static async Task<IResult> AcceptAsync(
        ShiftUpload upload,
        HttpContext http,
        ShiftAcceptance shifts,
        NpgsqlDataSource source,
        CancellationToken ct
    )
    {
        var register = await RegisterAuth.RequireAsync(http, source, ct, upload);
        var (accepted, rejected) = await Uploads.DecideAsync(() => shifts.AcceptAsync(register, upload, Build.Version, ct));
        return Results.Json(new ShiftReply(upload.RequestId, accepted, rejected), ContractsJson.Default.ShiftReply);
    }
}
