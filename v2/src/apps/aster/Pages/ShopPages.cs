using Npgsql;
using Shopper.Application.Orders;
using Shopper.Application.Store;
using Shopper.Apps.Aster.Setup;

namespace Shopper.Apps.Aster.Pages;

public sealed record ShopPage(
    ShopHead Shop,
    List<StoreCategory> Categories,
    Guid? Category,
    string Search,
    StoreList List,
    List<ReviewRow> Reviews
) : IInertiaPage
{
    public static string Component => "shop";

    public static async Task<IResult> Handle(
        string shop,
        Guid? id,
        string? q,
        int? page,
        Guid? branch,
        HttpContext http,
        NpgsqlDataSource source,
        CancellationToken ct
    )
    {
        await using var db = await source.OpenConnectionAsync(ct);
        var visit = await ShopVisit.OpenAsync(http, db, shop, branch, ct);
        var categories = await Storefront.CategoriesAsync(db, visit.OrgId, ct);
        if (id is not null && !categories.Exists(c => c.Id == id))
            throw ShopVisit.Missing();
        var search = (q ?? "").Trim();
        // Longer than any product's name finds nothing, and need not reach the database to say so.
        search = search[..Math.Min(search.Length, 100)];
        var list = await Storefront.ListAsync(db, visit.OrgId, visit.Branch, new StoreQuery(search, id, page ?? 1), ct);
        return Render(
            new ShopPage(
                visit.Shop,
                categories,
                id,
                search,
                list,
                id is null && search == "" && list.Page == 1
                    ? await Shopper.Application.Orders.Reviews.LatestAsync(db, visit.OrgId, ct)
                    : []
            )
        );
    }
}

public sealed record ShopProductPage(ShopHead Shop, StoreItem Product) : IInertiaPage
{
    public static string Component => "shop/product";

    public static async Task<IResult> Handle(
        string shop,
        Guid id,
        Guid? branch,
        HttpContext http,
        NpgsqlDataSource source,
        CancellationToken ct
    )
    {
        await using var db = await source.OpenConnectionAsync(ct);
        var visit = await ShopVisit.OpenAsync(http, db, shop, branch, ct);
        var product = await Storefront.ItemAsync(db, visit.OrgId, visit.Branch, id, ct) ?? throw ShopVisit.Missing();
        return Render(new ShopProductPage(visit.Shop, product));
    }
}

public sealed record ShopCartPage(ShopHead Shop, StoreQuote Quote) : IInertiaPage
{
    public static string Component => "shop/cart";

    public static async Task<IResult> Handle(
        string shop,
        Guid? branch,
        HttpContext http,
        NpgsqlDataSource source,
        CancellationToken ct
    )
    {
        await using var db = await source.OpenConnectionAsync(ct);
        var visit = await ShopVisit.OpenAsync(http, db, shop, branch, ct);
        return Render(new ShopCartPage(visit.Shop, await QuoteAsync(db, visit, ct)));
    }

    internal static Task<StoreQuote> QuoteAsync(NpgsqlConnection db, ShopVisit visit, CancellationToken ct) =>
        StorefrontQuote.ReadAsync(db, visit.OrgId, visit.Branch, visit.Basket.Items, DateTimeOffset.UtcNow, ct);
}

/// <param name="Attempt">Sent back with the order, so a form sent twice places one.</param>
public sealed record ShopCheckoutPage(ShopHead Shop, Guid Attempt, StoreQuote Quote, SlotChoices Choices, ShopProfile? Profile)
    : IInertiaPage
{
    public static string Component => "shop/checkout";

    public static async Task<IResult> Handle(string shop, HttpContext http, NpgsqlDataSource source, CancellationToken ct)
    {
        await using var db = await source.OpenConnectionAsync(ct);
        var visit = await ShopVisit.OpenAsync(http, db, shop, null, ct);
        ShopRoutes.Private(http);
        // A committed order whose reply was lost still has its basket cookie on this browser.
        if (
            visit.Basket.Items.Count != 0
            && await StorefrontOrders.ExistingAsync(db, visit.OrgId, visit.Basket.Key, ct) is { } placed
        )
        {
            if (!placed.Ended)
            {
                visit.Save(http, []);
                return Results.Redirect($"{visit.Address}/orders/{placed.Id}?t={visit.Basket.Key}");
            }
            visit = visit with { Basket = visit.Save(http, visit.Basket.Items) };
        }
        return Render(
            new ShopCheckoutPage(
                visit.Shop,
                visit.Basket.Key,
                await ShopCartPage.QuoteAsync(db, visit, ct),
                await StorefrontSlots.ReadAsync(db, visit.OrgId, visit.Branch, DateTimeOffset.UtcNow, ct),
                visit.Member is { } who ? await ShopProfile.ReadAsync(db, visit.OrgId, who, ct) : null
            )
        );
    }
}

/// <param name="Secret">The key the address already carries; cancelling sends it back. React keeps the name "key" to itself.</param>
public sealed record ShopOrderPage(
    ShopHead Shop,
    Guid Id,
    Guid? Secret,
    OrderView Order,
    bool CanPayByCard,
    bool CanPayByWallet,
    OrderCheckoutView? Payment,
    string? Review = null
) : IInertiaPage
{
    public static string Component => "shop/order";

    public static async Task<IResult> Handle(
        string shop,
        Guid id,
        string? t,
        string? reference,
        string? r,
        Reviews reviews,
        OrderCheckout checkout,
        OrderPayments payments,
        HttpContext http,
        NpgsqlDataSource source,
        CancellationToken ct
    )
    {
        var visit = await ShopRoutes.VisitAsync(http, source, shop, ct);
        if (Guid.TryParseExact(reference, "D", out var payment))
        {
            t ??= http.Request.Cookies[ShopPayments.ReturnKey];
            if (!Guid.TryParse(t, out var secret))
                throw ShopVisit.Missing();
            await using (var check = await source.OpenConnectionAsync(ct))
                if (await StorefrontOrders.ReadAsync(check, visit.OrgId, id, secret, ct) is null)
                    throw ShopVisit.Missing();
            // The browser refreshes pending orders from our records. A return from Paystack or a manual check verifies once.
            if (!http.Request.Headers.ContainsKey("X-Inertia-Partial-Data"))
                await payments.CheckAsync(visit.OrgId, id, payment, Build.Version, ct);
        }
        await using var db = await source.OpenConnectionAsync(ct);
        ShopRoutes.Private(http);
        if (r is not null)
        {
            var received = await reviews.OpenAsync(db, visit.OrgId, id, r, ct) ?? throw ShopVisit.Missing();
            return Render(new ShopOrderPage(visit.Shop, id, null, received, false, false, null, r));
        }
        // A wrong key and a wrong order look the same.
        if (!Guid.TryParse(t, out var key) || await StorefrontOrders.ReadAsync(db, visit.OrgId, id, key, ct) is not { } order)
            throw ShopVisit.Missing();
        return Render(
            new ShopOrderPage(
                visit.Shop,
                id,
                key,
                order,
                checkout.CardAvailable,
                await checkout.WalletAvailableAsync(db, visit.OrgId, ct),
                await OrderCheckout.ReadAsync(db, visit.OrgId, id, ct)
            )
        );
    }
}
