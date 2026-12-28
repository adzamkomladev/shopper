using Npgsql;
using Shopper.Api.Live;
using Shopper.Application.Access;
using Shopper.Application.Reports;
using Shopper.Domain;
using Shopper.Domain.Access;
using Shopper.Domain.Receipts;
using Shopper.Persistence.Commands;

namespace Shopper.Api.Pages;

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
public sealed record SalePage(ReceiptDocument Receipt) : IInertiaPage
{
    public static string Component => "sale";

    public static async Task<IResult> Handle(Guid id, HttpContext http, NpgsqlDataSource source, CancellationToken ct)
    {
        await using var db = await source.OpenConnectionAsync(ct);
        var user = WebUser.Of(http);
        var receipt = await TradingDay.ReceiptAsync(db, user.OrgId, user.Branches, id, ct);
        return receipt is null ? Results.NotFound() : Render(new SalePage(receipt));
    }
}

internal static class SaleRoutes
{
    public static void MapSales(this IEndpointRouteBuilder pages)
    {
        pages.MapGet("/sales", SalesPage.Handle).Needs(Permissions.ReadReports).WithName("sales");
        pages.MapGet("/sales/{id:guid}", SalePage.Handle).Needs(Permissions.Sell).WithName("sales.show");
    }
}
