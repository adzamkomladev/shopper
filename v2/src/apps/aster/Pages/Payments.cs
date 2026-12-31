using Npgsql;
using Shopper.Application.Orders;
using Shopper.Domain.Access;
using Shopper.Persistence.Commands;

namespace Shopper.Apps.Aster.Pages;

public sealed record PaymentsPage(List<PaymentException> Rows, int Page, bool Next) : IInertiaPage
{
    public static string Component => "payments";

    internal static async Task<IResult> Handle(int? page, HttpContext http, NpgsqlDataSource source, CancellationToken ct)
    {
        var user = WebUser.Of(http);
        var at = Math.Max(1, page ?? 1);
        await using var db = await source.OpenConnectionAsync(ct);
        var rows = await PaymentExceptions.ReadAsync(db, user.OrgId, user.Branches, at, ct);
        return Render(new PaymentsPage(rows.Take(PaymentExceptions.Size).ToList(), at, rows.Count > PaymentExceptions.Size));
    }
}

public sealed record RecordRefundForm(string? Reference);

internal static class PaymentPages
{
    public static void MapPaymentPages(this IEndpointRouteBuilder pages)
    {
        pages.MapGet("/manage/payments", PaymentsPage.Handle).Needs(Permissions.Reconcile).WithName("payments");
        pages.MapPost("/manage/payments/{id:guid}/record", RecordAsync).Needs(Permissions.Reconcile).WithName("payments.record");
    }

    private static async Task<IResult> RecordAsync(
        Guid id,
        RecordRefundForm form,
        HttpContext http,
        CommandRunner commands,
        CancellationToken ct
    )
    {
        await PaymentExceptions.RecordAsync(commands, WebUser.Of(http).Context(), id, form.Reference, ct);
        return Results.Redirect("/manage/payments");
    }
}
