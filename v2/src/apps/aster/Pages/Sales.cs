using Npgsql;
using Shopper.Application.Access;
using Shopper.Application.Assets;
using Shopper.Application.Reports;
using Shopper.Apps.Aster.Live;
using Shopper.Domain;
using Shopper.Domain.Access;
using Shopper.Domain.Receipts;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Apps.Aster.Pages;

public sealed record SalesPage(
    [property: InertiaPropType(typeof(List<SaleRow>))] InertiaProp Sales,
    [property: InertiaPropType(typeof(DayTotals))] InertiaProp Totals
) : IInertiaPage
{
    private const int Shown = 100;
    public static string Component => "sales";

    public static IResult Handle(HttpContext http, NpgsqlDataSource source)
    {
        var user = WebUser.Of(http);
        var report = new TradingDay(user.OrgId, user.Branches, Accra.Day(DateTimeOffset.UtcNow));
        var changed = LiveEvents.Of(user.OrgId, Topics.Sales);
        return Render(
            new SalesPage(
                Prop(async ct =>
                    {
                        await using var db = await source.OpenConnectionAsync(ct);
                        return await report.RowsAsync(db, Shown, ct);
                    })
                    .Live(changed),
                Prop(async ct =>
                    {
                        await using var db = await source.OpenConnectionAsync(ct);
                        return await report.TotalsAsync(db, ct);
                    })
                    .Live(changed)
            )
        );
    }
}

/// <summary>One saved sale and its stored receipt.</summary>
public sealed record SalePage(ReceiptDocument Receipt, string? Pdf, ReceiptStamp? Stamp) : IInertiaPage
{
    public static string Component => "sale";

    public static async Task<IResult> Handle(Guid id, HttpContext http, NpgsqlDataSource source, CancellationToken ct)
    {
        await using var db = await source.OpenConnectionAsync(ct);
        var user = WebUser.Of(http);
        var receipt = await TradingDay.ReceiptAsync(db, user.OrgId, user.Branches, id, ct);
        if (receipt is null)
            return Results.NotFound();
        var available = await db.FirstAsync(
            $"""
            SELECT receipt_asset_id IS NOT NULL OR EXISTS (SELECT FROM browser_receipt b WHERE b.org_id=s.org_id AND b.sale_id=s.id)
            FROM sale s WHERE org_id={user.OrgId} AND id={id}
            """,
            r => r.GetBoolean(0),
            ct
        );
        var stamp = await ReceiptStamp.ReadAsync(db, user.OrgId, id, receipt, ct);
        return Render(new SalePage(receipt, available ? $"/sales/{id}/receipt.pdf" : null, stamp));
    }
}

internal static class SaleRoutes
{
    private static async Task<IResult> DownloadAsync(Guid id, HttpContext http, ReceiptFiles files, CancellationToken ct)
    {
        var user = WebUser.Of(http);
        http.Response.Headers.CacheControl = "private, no-store";
        try
        {
            var file = await files.ReadAsync(user.OrgId, user.Branches, id, ct);
            return file is null ? Results.NotFound() : Results.File(file, "application/pdf", $"receipt-{id}.pdf");
        }
        catch (RuleException issue) when (issue.Code is "STORAGE_OFF" or "CONFLICT")
        {
            return Results.Text(issue.Message, statusCode: issue.Code == "CONFLICT" ? 409 : 503);
        }
        catch (Exception issue) when (!ct.IsCancellationRequested && issue is HttpRequestException or OperationCanceledException)
        {
            return Results.Text("The receipt store is unavailable. Try again later.", statusCode: 503);
        }
    }

    public static void MapSales(this IEndpointRouteBuilder pages)
    {
        pages.MapGet("/sales/{id:guid}/receipt.pdf", DownloadAsync).Needs(Permissions.Sell).WithName("sales.download");
        pages.MapGet("/sales", SalesPage.Handle).Needs(Permissions.ReadReports).WithName("sales");
        pages.MapGet("/sales/{id:guid}", SalePage.Handle).Needs(Permissions.Sell).WithName("sales.show");
    }
}
