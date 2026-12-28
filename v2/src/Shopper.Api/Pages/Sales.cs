using Npgsql;
using Shopper.Api.Live;
using Shopper.Application.Access;
using Shopper.Application.Reports;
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
        var orgId = WebUser.Of(http).OrgId;
        var changed = LiveEvents.Of(orgId, Topics.Sales);
        return Render(
            new SalesPage(
                Prop(async ct =>
                    {
                        await using var db = await source.OpenConnectionAsync(ct);
                        return await SalesToday.RowsAsync(db, orgId, Shown, ct);
                    })
                    .Live(changed),
                Prop(async ct =>
                    {
                        await using var db = await source.OpenConnectionAsync(ct);
                        return await SalesToday.TotalsAsync(db, orgId, ct);
                    })
                    .Live(changed)
            )
        );
    }
}

/// <summary>One saved sale and its stored receipt. <paramref name="New"/> puts the change to give back first.</summary>
public sealed record SalePage(ReceiptDocument Receipt, bool New) : IInertiaPage
{
    public static string Component => "sale";

    public static async Task<IResult> Handle(Guid id, bool? @new, HttpContext http, NpgsqlDataSource source, CancellationToken ct)
    {
        await using var db = await source.OpenConnectionAsync(ct);
        var receipt = await SalesToday.ReceiptAsync(db, WebUser.Of(http).OrgId, id, ct);
        return receipt is null ? Results.NotFound() : Render(new SalePage(receipt, @new ?? false));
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
