using Npgsql;
using Shopper.Application.Access;
using Shopper.Application.Catalogue;
using Shopper.Apps.Aster.Live;
using Shopper.Apps.Aster.Setup;
using Shopper.Contracts;
using Shopper.Domain;
using Shopper.Domain.Access;
using Shopper.Persistence.Commands;

namespace Shopper.Apps.Aster.Pages;

public sealed record ProductsPage(
    string Search,
    [property: InertiaPropType(typeof(List<ProductRow>))] InertiaProp Products,
    [property: InertiaPropType(typeof(List<PriceChange>))] InertiaProp History,
    [property: InertiaPropType(typeof(ProductRow))] InertiaProp Selected,
    bool MayPrice
) : IInertiaPage
{
    public static string Component => "products";

    /// <summary>The open product is in the address, so a manager can send a colleague straight to it.</summary>
    public static IResult Handle(string? search, Guid? product, HttpContext http, NpgsqlDataSource source)
    {
        var user = WebUser.Of(http);
        var changed = LiveEvents.Of(user.OrgId, Topics.Catalogue);
        return Render(
            new ProductsPage(
                search ?? "",
                Prop(async ct =>
                    {
                        await using var db = await source.OpenConnectionAsync(ct);
                        return await ProductList.SearchAsync(db, user.OrgId, null, search, ProductList.PageSize, ct);
                    })
                    .Live(changed),
                Prop(async ct =>
                    {
                        if (product is not { } id)
                            return [];
                        await using var db = await source.OpenConnectionAsync(ct);
                        return await ProductList.HistoryAsync(db, user.OrgId, id, ct);
                    })
                    .Live(changed),
                Prop(async ct =>
                    {
                        if (product is not { } id)
                            return null;
                        await using var db = await source.OpenConnectionAsync(ct);
                        return await ProductList.FindAsync(db, user.OrgId, id, ct);
                    })
                    .Live(changed),
                user.Branches.Length == 0 && user.Permissions.Contains(Permissions.WriteProducts)
            )
        );
    }
}

/// <summary>The amount arrives as typed. This is where it becomes money, so the browser never does arithmetic on it.</summary>
public sealed record PriceForm(string? Amount, string? Reason, DateTimeOffset? StartsAt, string? ExpectedVersion = null);

internal static class ProductRoutes
{
    public static void MapProducts(this IEndpointRouteBuilder pages)
    {
        pages.MapGet("/products", ProductsPage.Handle).Needs(Permissions.ReadProducts).WithName("products");
        pages.MapPost("/products/{id:guid}/price", SetPriceAsync).Needs(Permissions.WriteProducts).WithName("products.price");
    }

    private static async Task<IResult> SetPriceAsync(
        Guid id,
        PriceForm form,
        HttpContext http,
        Prices prices,
        CancellationToken ct
    )
    {
        var amount = Money.TryParse(form.Amount, out var typed)
            ? typed
            : throw new RuleException("PRICE_INVALID", "Enter a price like 12.50.");
        await prices.SetAsync(
            WebUser.Of(http).Context(),
            id,
            new SetPriceRequest(amount, form.Reason ?? "", ValidFrom: form.StartsAt, ExpectedVersion: form.ExpectedVersion),
            ct
        );
        return Back($"/products?product={id}");
    }
}
