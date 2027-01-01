using System.Buffers.Text;
using System.Globalization;
using Npgsql;
using Shopper.Application.Orders;
using Shopper.Application.Store;
using Shopper.Domain;
using Shopper.Server.Setup;

namespace Shopper.Apps.Aster.Pages;

/// <summary>What every public page shows around itself.</summary>
/// <param name="Slug">The shop's code as it is stored, whatever case the address used.</param>
/// <param name="Count">How many different products are in the basket.</param>
public sealed record ShopHead(
    string Slug,
    string Name,
    StoreBranch Branch,
    List<StoreBranch> Branches,
    int Count,
    bool Accounts,
    string? Challenge
);

/// <summary>
/// Someone in a public shop, identified by an optional shopper session. The shop comes from the address, never from
/// a staff session.
/// </summary>
internal sealed record ShopVisit(Guid OrgId, ShopHead Shop, ShopBasket Basket, ShopSession? Member)
{
    public const string Root = "/shop";
    public const int MostLines = 100;
    private const string Cookie = "shop-basket";

    public static async ValueTask<object?> CachePublicPage(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        var result = await next(context);
        if (
            result is not InertiaResult page
            || http.Request.QueryString.HasValue
            || http.User.Identity?.IsAuthenticated == true
            || http.Request.Headers.ContainsKey("Authorization")
            || http.Request.Cookies.ContainsKey(ShopAccess.Cookie)
            || http.Request.Cookies.ContainsKey(Cookie)
        )
            return result;

        var shop = page.Props switch
        {
            ShopPage catalogue => catalogue.Shop,
            ShopProductPage product => product.Shop,
            _ => null,
        };
        if (shop is not null && !http.Request.Headers.ContainsKey("X-Inertia-Prewarm"))
            http.RequestServices.GetRequiredService<ShopTraffic>().Visit(shop.Slug);

        return page.WithSsrCache(duration: TimeSpan.FromHours(1), staleFor: TimeSpan.FromMinutes(10), renderBehind: true);
    }

    public ShopSession SignedIn => Member ?? throw Missing();
    public Guid Branch => Shop.Branch.Id;
    public string Address => $"{Root}/{Shop.Slug}";

    /// <param name="branch">A branch the address names. It is kept for the next page.</param>
    public static async Task<ShopVisit> OpenAsync(
        HttpContext http,
        NpgsqlConnection db,
        string slug,
        Guid? branch,
        CancellationToken ct
    )
    {
        var shop = await Storefront.FindAsync(db, slug, ct) ?? throw Missing();
        var basket = Read(http.Request.Cookies[Cookie]);
        var branches = await Storefront.BranchesAsync(db, shop.OrgId, ct);
        var kept = branch is null ? branches.Find(b => b.Id == basket.Branch) ?? branches.FirstOrDefault() : null;
        var site = kept ?? branches.Find(b => b.Id == branch) ?? throw Missing();
        var member = await ShopSession.ReadAsync(db, shop.OrgId, http.Request.Cookies[ShopAccess.Cookie], ct);
        var accounts = member is not null || http.RequestServices.GetRequiredService<ShopLogin>().Ready;
        var visit = new ShopVisit(
            shop.OrgId,
            new ShopHead(
                shop.Slug,
                shop.Name,
                site,
                branches,
                basket.Items.Count,
                accounts,
                http.RequestServices.GetRequiredService<ShopChallenge>().SiteKey
            ),
            basket,
            member
        );
        if (branch is not null && branch != basket.Branch)
            return visit with { Basket = visit.Save(http, basket.Items) };
        return visit;
    }

    public static RuleException Missing() => new("NOT_FOUND", "There is nothing at this address.");

    /// <summary>A changed basket is a new checkout, so it gets a new key: an earlier order never answers for it.</summary>
    public ShopBasket Save(HttpContext http, IReadOnlyList<BasketItem> items)
    {
        var basket = new ShopBasket(Branch, Guid.NewGuid(), items);
        http.Response.Cookies.Append(Cookie, Write(basket), Options(http));
        return basket;
    }

    private CookieOptions Options(HttpContext http) =>
        new()
        {
            Path = Address,
            HttpOnly = true,
            Secure = http.Request.IsHttps,
            SameSite = SameSiteMode.Lax,
            MaxAge = TimeSpan.FromDays(30),
        };

    /// <summary>branch.key.product-quantity.product-quantity…, short enough that a full basket fits one cookie.</summary>
    private static string Write(ShopBasket basket) =>
        string.Join('.', [Short(basket.Branch ?? Guid.Empty), Short(basket.Key), .. basket.Items.Select(Line)]);

    private static string Line(BasketItem item) =>
        string.Create(CultureInfo.InvariantCulture, $"{Short(item.ProductId)}{item.Quantity}");

    /// <summary>The browser can send anything here. What cannot be read is left out.</summary>
    private static ShopBasket Read(string? cookie)
    {
        var parts = (cookie ?? "").Split('.');
        if (parts.Length < 2 || Id(parts[0]) is not { } branch || Id(parts[1]) is not { } key)
            return new ShopBasket(null, Guid.NewGuid(), []);
        var items = new List<BasketItem>();
        foreach (var part in parts.Skip(2).Take(MostLines))
            if (
                part.Length > 22
                && Id(part[..22]) is { } product
                && int.TryParse(part.AsSpan(22), NumberStyles.None, CultureInfo.InvariantCulture, out var quantity)
                && quantity is > 0 and <= ShopRoutes.MostOfOne
                && items.TrueForAll(i => i.ProductId != product)
            )
                items.Add(new BasketItem(product, quantity));
        return new ShopBasket(branch, key, items);
    }

    private static string Short(Guid id) => Base64Url.EncodeToString(id.ToByteArray());

    private static Guid? Id(string text)
    {
        Span<byte> bytes = stackalloc byte[16];
        return
            text.Length == 22 && Base64Url.IsValid(text) && Base64Url.TryDecodeFromChars(text, bytes, out var read) && read == 16
            ? new Guid(bytes)
            : null;
    }
}
