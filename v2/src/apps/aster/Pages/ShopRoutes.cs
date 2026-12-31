using Npgsql;
using Shopper.Application.Orders;
using Shopper.Domain;
using Shopper.Persistence.Commands;
using Shopper.Server.Setup;

namespace Shopper.Apps.Aster.Pages;

public sealed record ShopLineForm(Guid Product, string? Quantity);

public sealed record ShopQuantityForm(string? Quantity);

public sealed record ShopCancelForm(Guid Key);

/// <summary>The public shop, at v1's addresses. An order opens only with its own key.</summary>
internal static class ShopRoutes
{
    /// <summary>The most of one product in a basket, in thousandths, as in v1.</summary>
    public const int MostOfOne = 1_000_000;

    public static void MapShop(this IEndpointRouteBuilder pages)
    {
        var shop = pages.MapGroup($"{ShopVisit.Root}/{{shop}}").AddEndpointFilter(ShowMissing);
        shop.MapGet("", ShopPage.Handle).AddEndpointFilter(ShopVisit.CachePublicPage).WithName("shop");
        shop.MapGet("/categories/{id:guid}", ShopPage.Handle).WithName("shop.category");
        shop.MapGet("/products/{id:guid}", ShopProductPage.Handle)
            .AddEndpointFilter(ShopVisit.CachePublicPage)
            .WithName("shop.product");
        shop.MapGet("/images/{id:guid}", ShopPhotos.GetAsync).WithName("shop.photo");
        shop.MapGet("/cart", ShopCartPage.Handle).WithName("shop.cart");
        shop.MapPost("/cart", AddAsync).WithName("shop.cart.add");
        shop.MapPut("/cart/{product:guid}", SetAsync).WithName("shop.cart.set");
        shop.MapGet("/checkout", ShopCheckoutPage.Handle).WithName("shop.checkout");
        shop.MapPost("/orders", PlaceAsync).RequireRateLimiting(Services.OrderLimit).WithName("shop.orders.place");
        shop.MapPost("/orders/{id:guid}/review", ReviewAsync)
            .RequireRateLimiting(Services.OrderLimit)
            .WithName("shop.orders.review");
        shop.MapPayments();
        shop.MapAccess();
        shop.MapAccounts();
        shop.MapGet("/orders/{id:guid}", ShopOrderPage.Handle).WithName("shop.order");
        shop.MapPost("/orders/{id:guid}/cancel", CancelAsync).WithName("shop.orders.cancel");
    }

    /// <summary>A page about one shopper: no cache and no search engine keeps it.</summary>
    public static void Private(HttpContext http)
    {
        http.Response.Headers.CacheControl = "no-store";
        http.Response.Headers["X-Robots-Tag"] = "noindex";
    }

    private static async ValueTask<object?> ShowMissing(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        try
        {
            return await next(context);
        }
        catch (RuleException refused) when (refused.Code == "NOT_FOUND")
        {
            return Results.StatusCode(StatusCodes.Status404NotFound);
        }
    }

    private static async Task<IResult> AddAsync(
        string shop,
        ShopLineForm form,
        HttpContext http,
        NpgsqlDataSource source,
        CancellationToken ct
    )
    {
        await using var db = await source.OpenConnectionAsync(ct);
        var visit = await ShopVisit.OpenAsync(http, db, shop, null, ct);
        var item = await Storefront.ItemAsync(db, visit.OrgId, visit.Branch, form.Product, ct);
        if (item is not { Available: true })
            throw new RuleException("STOCK_SHORT", "This is not available at this branch now.");
        var items = visit.Basket.Items.ToList();
        var at = items.FindIndex(i => i.ProductId == item.Id);
        var line = new BasketItem(item.Id, Amount(form.Quantity, item.Unit, at < 0 ? 0 : items[at].Quantity));
        if (at >= 0)
            items[at] = line;
        else if (items.Count < ShopVisit.MostLines)
            items.Add(line);
        else
            throw new RuleException("BASKET_FULL", "The basket is full. Order these first.");
        visit.Save(http, items);
        return Back(visit.Address);
    }

    /// <summary>Zero takes the product out.</summary>
    private static async Task<IResult> SetAsync(
        string shop,
        Guid product,
        ShopQuantityForm form,
        HttpContext http,
        NpgsqlDataSource source,
        CancellationToken ct
    )
    {
        await using var db = await source.OpenConnectionAsync(ct);
        var visit = await ShopVisit.OpenAsync(http, db, shop, null, ct);
        var items = visit.Basket.Items.ToList();
        var at = items.FindIndex(i => i.ProductId == product);
        if (at >= 0 && form.Quantity?.Trim() == "0")
            items.RemoveAt(at);
        else if (at >= 0)
        {
            var item = await Storefront.ItemAsync(db, visit.OrgId, visit.Branch, product, ct);
            items[at] = new BasketItem(product, Amount(form.Quantity, item?.Unit, 0));
        }
        visit.Save(http, items);
        return Back($"{visit.Address}/cart");
    }

    private static async Task<IResult> PlaceAsync(
        string shop,
        OrderRequest form,
        ShopChallenge challenge,
        HttpContext http,
        NpgsqlDataSource source,
        StorefrontOrders orders,
        CancellationToken ct
    )
    {
        var visit = await VisitAsync(http, source, shop, ct);
        await challenge.RequireAsync(http, "order", ct);
        var id = await orders.PlaceAsync(Context(visit), visit.Branch, visit.Basket, form, ct, visit.Member?.Account);
        // An old form sent again must not empty the basket that came after it.
        if (visit.Basket.Key == form.Key)
            visit.Save(http, []);
        return Results.Redirect($"{visit.Address}/orders/{id}?t={form.Key}");
    }

    private static async Task<IResult> ReviewAsync(
        string shop,
        Guid id,
        OrderReviewForm form,
        HttpContext http,
        NpgsqlDataSource source,
        Reviews reviews,
        CancellationToken ct
    )
    {
        var visit = await VisitAsync(http, source, shop, ct);
        await reviews.SubmitAsync(Context(visit), id, form, ct);
        var proof = form.Key is { } key ? $"t={key}" : $"r={form.Review}";
        return Results.Redirect($"{visit.Address}/orders/{id}?{proof}");
    }

    private static async Task<IResult> CancelAsync(
        string shop,
        Guid id,
        ShopCancelForm form,
        HttpContext http,
        NpgsqlDataSource source,
        OrderHolds holds,
        CancellationToken ct
    )
    {
        var visit = await VisitAsync(http, source, shop, ct);
        await using (var db = await source.OpenConnectionAsync(ct))
            if (await StorefrontOrders.ReadAsync(db, visit.OrgId, id, form.Key, ct) is null)
                throw ShopVisit.Missing();
        await holds.CancelAsync(Context(visit), id, ct);
        return Results.Redirect($"{visit.Address}/orders/{id}?t={form.Key}");
    }

    /// <summary>Gives its connection back before the command takes one.</summary>
    internal static async Task<ShopVisit> VisitAsync(HttpContext http, NpgsqlDataSource source, string shop, CancellationToken ct)
    {
        await using var db = await source.OpenConnectionAsync(ct);
        return await ShopVisit.OpenAsync(http, db, shop, null, ct);
    }

    private static CommandContext Context(ShopVisit visit) => new(visit.OrgId, Build.Version);

    private static long Amount(string? typed, string? unit, long already)
    {
        if (!Quantity.TryParse(typed, out var thousandths) || thousandths <= 0 || thousandths + already > MostOfOne)
            throw new RuleException("QUANTITY_INVALID", "Enter a quantity between 0.001 and 1,000.");
        if (unit == "each" && thousandths % Quantity.One != 0)
            throw new RuleException("QUANTITY_INVALID", "This is sold whole. Enter 1, 2, 3…");
        return thousandths + already;
    }
}
