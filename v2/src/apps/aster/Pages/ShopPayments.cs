using System.Security.Cryptography;
using Npgsql;
using Shopper.Application.Orders;
using Shopper.Apps.Aster.Setup;
using Shopper.Persistence;

namespace Shopper.Apps.Aster.Pages;

internal static class ShopPayments
{
    internal const string ReturnKey = "shop-return";

    public static void MapPayments(this RouteGroupBuilder shop)
    {
        shop.MapPost("/orders/{id:guid}/pay", PayAsync).RequireRateLimiting(Services.OrderLimit).WithName("shop.orders.pay");
        shop.MapPost("/orders/{id:guid}/pay/code", CodeAsync)
            .RequireRateLimiting(Services.OrderLimit)
            .WithName("shop.orders.code");
        shop.MapGet("/orders/{id:guid}/receipt", ReceiptAsync).WithName("shop.orders.receipt");
    }

    private static async Task<IResult> PayAsync(
        string shop,
        Guid id,
        PayOrder form,
        HttpContext http,
        NpgsqlDataSource source,
        OrderCheckout checkout,
        CancellationToken ct
    )
    {
        var visit = await ShopRoutes.VisitAsync(http, source, shop, ct);
        await checkout.StartAsync(new(visit.OrgId, Build.Version), id, form, ct);
        var order = $"{visit.Address}/orders/{id}";
        // Never put the private viewing key in the payment provider's callback URL.
        http.Response.Cookies.Append(
            ReturnKey,
            form.Key.ToString(),
            new CookieOptions
            {
                Path = order,
                HttpOnly = true,
                Secure = http.Request.IsHttps,
                SameSite = SameSiteMode.Lax,
                MaxAge = TimeSpan.FromHours(2),
            }
        );
        return Results.Redirect($"{order}?t={form.Key}");
    }

    private static async Task<IResult> CodeAsync(
        string shop,
        Guid id,
        OrderCode form,
        HttpContext http,
        NpgsqlDataSource source,
        OrderPrompts prompts,
        CancellationToken ct
    )
    {
        var visit = await ShopRoutes.VisitAsync(http, source, shop, ct);
        await prompts.SubmitAsync(new(visit.OrgId, Build.Version), id, form, ct);
        return Results.Redirect($"{visit.Address}/orders/{id}?t={form.Key}");
    }

    private static async Task<IResult> ReceiptAsync(
        string shop,
        Guid id,
        string? t,
        HttpContext http,
        NpgsqlDataSource source,
        CancellationToken ct
    )
    {
        if (!Guid.TryParse(t, out var key))
            return Results.NotFound();
        await using var db = await source.OpenConnectionAsync(ct);
        var visit = await ShopVisit.OpenAsync(http, db, shop, null, ct);
        ShopRoutes.Private(http);
        if (await StorefrontOrders.ReadAsync(db, visit.OrgId, id, key, ct) is null)
            return Results.NotFound();
        var copy = await db.FirstAsync(
            $"SELECT pdf,sha256 FROM order_receipt WHERE org_id={visit.OrgId} AND order_id={id}",
            r => new { Bytes = r.GetFieldValue<byte[]>(0), Hash = r.GetString(1) },
            ct
        );
        return copy is not null && Convert.ToHexStringLower(SHA256.HashData(copy.Bytes)) == copy.Hash
            ? Results.File(copy.Bytes, "application/pdf", "receipt.pdf")
            : Results.NotFound();
    }
}
