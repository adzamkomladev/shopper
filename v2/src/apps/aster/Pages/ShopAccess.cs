using Npgsql;
using Shopper.Application.Store;
using Shopper.Apps.Aster.Setup;

namespace Shopper.Apps.Aster.Pages;

public sealed record PhoneForm(string? Phone);

public sealed record VerifyForm(string? Code);

public sealed record ShopLoginPage(ShopHead Shop, Guid? Login) : IInertiaPage
{
    public static string Component => "shop/signin";
}

internal static class ShopAccess
{
    internal const string Cookie = "shop-session";

    public static void MapAccess(this RouteGroupBuilder group)
    {
        group.MapGet("/signin", ShowAsync).WithName("shop.signin");
        group.MapPost("/signin", StartAsync).RequireRateLimiting(Services.OrderLimit).WithName("shop.signin.start");
        group
            .MapPost("/signin/{id:guid}/resend", ResendAsync)
            .RequireRateLimiting(Services.OrderLimit)
            .WithName("shop.signin.resend");
        group
            .MapPost("/signin/{id:guid}/verify", VerifyAsync)
            .RequireRateLimiting(Services.OrderLimit)
            .WithName("shop.signin.verify");
        group.MapPost("/signout", EndAsync).WithName("shop.signout");
    }

    private static async Task<IResult> ShowAsync(
        string shop,
        Guid? login,
        HttpContext http,
        NpgsqlDataSource source,
        CancellationToken ct
    )
    {
        var visit = await ShopRoutes.VisitAsync(http, source, shop, ct);
        ShopRoutes.Private(http);
        if (visit.Member is not null)
            return Results.Redirect($"{visit.Address}/account");
        if (!visit.Shop.Accounts)
            throw ShopVisit.Missing();
        return Render(new ShopLoginPage(visit.Shop, login));
    }

    private static async Task<IResult> StartAsync(
        string shop,
        PhoneForm form,
        ShopChallenge challenge,
        HttpContext http,
        NpgsqlDataSource source,
        ShopLogin login,
        CancellationToken ct
    )
    {
        var visit = await ShopRoutes.VisitAsync(http, source, shop, ct);
        await challenge.RequireAsync(http, "signin", ct);
        var id = await login.StartAsync(new(visit.OrgId, Build.Version), form.Phone, ct);
        return Results.Redirect($"{visit.Address}/signin?login={id}");
    }

    private static async Task<IResult> ResendAsync(
        string shop,
        Guid id,
        HttpContext http,
        NpgsqlDataSource source,
        ShopLogin login,
        CancellationToken ct
    )
    {
        var visit = await ShopRoutes.VisitAsync(http, source, shop, ct);
        await login.ResendAsync(new(visit.OrgId, Build.Version), id, ct);
        return Results.Redirect($"{visit.Address}/signin?login={id}");
    }

    private static async Task<IResult> VerifyAsync(
        string shop,
        Guid id,
        VerifyForm form,
        HttpContext http,
        NpgsqlDataSource source,
        ShopLogin login,
        CancellationToken ct
    )
    {
        var visit = await ShopRoutes.VisitAsync(http, source, shop, ct);
        var token = await login.VerifyAsync(new(visit.OrgId, Build.Version), id, form.Code, ct);
        http.Response.Cookies.Append(Cookie, token, Options(visit, http));
        return Results.Redirect($"{visit.Address}/account");
    }

    private static async Task<IResult> EndAsync(
        string shop,
        HttpContext http,
        NpgsqlDataSource source,
        Shopper.Persistence.Commands.CommandRunner commands,
        CancellationToken ct
    )
    {
        var visit = await ShopRoutes.VisitAsync(http, source, shop, ct);
        if (visit.Member is { } member)
            await member.EndAsync(commands, new(visit.OrgId, Build.Version), ct);
        http.Response.Cookies.Delete(Cookie, Options(visit, http));
        return Results.Redirect(visit.Address);
    }

    private static CookieOptions Options(ShopVisit visit, HttpContext http) =>
        new()
        {
            HttpOnly = true,
            SameSite = SameSiteMode.Lax,
            Secure = http.Request.IsHttps,
            Path = visit.Address,
            MaxAge = TimeSpan.FromDays(30),
        };
}
