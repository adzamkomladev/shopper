using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Npgsql;
using Shopper.Application.Access;
using Shopper.Application.Verification;
using Shopper.Domain;
using Shopper.Domain.Access;
using Shopper.Persistence;
using Shopper.Server.Setup;

namespace Shopper.Server.Pages;

public sealed record SignInPage(string? Shop, bool Hosted, bool Signup) : IInertiaPage
{
    public static string Component => "sign-in";
}

public sealed record SignInForm(string? Email, string? Password, string? ShopCode = null);

public static class SignInRoutes
{
    public static void MapSignIn(this IEndpointRouteBuilder pages, bool admin = false)
    {
        if (admin)
            pages.MapGet("/", () => Results.Redirect("/platform")).RequireAuthorization().WithName("home");
        else
            pages.MapGet("/", Home).RequireAuthorization().WithName("home");
        pages.MapGet("/sign-in", ShowAsync).WithName("signIn");
        pages.MapPost("/sign-in", SubmitAsync).RequireRateLimiting(Services.SignInLimit).WithName("signIn.store");
        pages.MapPost("/sign-out", LeaveAsync).WithName("signOut");
    }

    /// <summary>Opens on the person's main work: selling for a cashier, products for a manager.</summary>
    private static async Task<IResult> Home(HttpContext http, NpgsqlDataSource source, CancellationToken ct)
    {
        var user = WebUser.Of(http);
        var may = user.Permissions;

        if (may.Contains("billing.manage"))
        {
            await using var db = await source.OpenConnectionAsync(ct);
            if (await db.FirstAsync($"SELECT mode='relay' FROM org WHERE id={user.OrgId}", r => r.GetBoolean(0), ct))
                return Results.Redirect("/billing/licence");
        }
        return Results.Redirect(
            may.Contains(Permissions.WriteProducts) ? "/products"
            : may.Contains(Permissions.Sell) ? "/checkout"
            : may.Contains(Permissions.ReadProducts) ? "/products"
            : "/manage"
        );
    }

    private static async Task<IResult> ShowAsync(HttpContext http, NpgsqlDataSource source, PublicSite site, CancellationToken ct)
    {
        if (WebUser.Find(http) is not null)
            return Results.Redirect("/");
        if (site.Hosted)
            return Render(new SignInPage("Your shop", true, site.CanRegister));
        await using var db = await source.OpenConnectionAsync(ct);
        return Render(
            new SignInPage(
                await db.FirstAsync($"SELECT name FROM org ORDER BY id LIMIT 1", r => r.GetString(0), ct),
                false,
                false
            )
        );
    }

    private static async Task<IResult> SubmitAsync(
        SignInForm form,
        string? returnUrl,
        HttpContext http,
        WebSignIn signIn,
        PublicSite site,
        CancellationToken ct
    )
    {
        if (site.Hosted && string.IsNullOrWhiteSpace(form.ShopCode))
            throw new RuleException("MALFORMED", "Enter your shop code.");
        if (string.IsNullOrWhiteSpace(form.Email) || string.IsNullOrEmpty(form.Password))
            throw new RuleException("MALFORMED", "Enter your email and password.");
        var (who, refused) = await signIn.SignInAsync(form.Email, form.Password, ct, form.ShopCode);
        if (who is null)
            throw new RuleException(
                "SIGN_IN",
                refused!.LockedUntil is { } until ? $"{refused.Message} Try again at {until:HH:mm}." : refused.Message
            );
        await http.SignInAsync(WebUser.Principal(who, CookieAuthenticationDefaults.AuthenticationScheme));
        // Only a path on this site: "//elsewhere" and full addresses go home instead.
        var local = returnUrl is ['/', ..] && returnUrl is not ['/', '/' or '\\', ..];
        return Results.Redirect(local ? returnUrl! : "/");
    }

    private static async Task<IResult> LeaveAsync(HttpContext http, BrowserRegister register, CancellationToken ct)
    {
        if (WebUser.Find(http) is { } user)
            await register.LeaveAsync(http, user, ct);
        await http.SignOutAsync();
        return Results.Redirect("/sign-in");
    }
}
