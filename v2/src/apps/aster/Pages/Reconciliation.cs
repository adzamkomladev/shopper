using Shopper.Application.Payments;

namespace Shopper.Apps.Aster.Pages;

public sealed record SettlementForm(DateOnly Day);

public sealed record SettlementStarted(bool Started);

internal static class Reconciliation
{
    internal static async Task<IResult> RefreshAsync(
        SettlementForm form,
        HttpContext http,
        Settlements settlements,
        IMomoProvider provider,
        CancellationToken ct
    )
    {
        if (!provider.Ready)
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        await settlements.RequestAsync(WebUser.Of(http).Context(), form.Day, ct);
        return Results.Json(
            new SettlementStarted(true),
            PagesJson.Default.SettlementStarted,
            statusCode: StatusCodes.Status202Accepted
        );
    }
}
