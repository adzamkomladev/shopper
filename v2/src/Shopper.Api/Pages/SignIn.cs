using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Npgsql;
using Shopper.Api.Setup;
using Shopper.Application.Access;
using Shopper.Domain;
using Shopper.Domain.Access;
using Shopper.Persistence;

namespace Shopper.Api.Pages;

public sealed record SignInPage(string? Shop) : IInertiaPage
{
    public static string Component => "sign-in";
}

public sealed record SignInForm(string? Email, string? Password);

internal static class SignInRoutes
{
    public static void MapSignIn(this IEndpointRouteBuilder pages)
    {
        pages.MapGet("/", Home).RequireAuthorization().WithName("home");
        pages.MapGet("/sign-in", ShowAsync).WithName("signIn");
        pages.MapPost("/sign-in", SubmitAsync).RequireRateLimiting(Services.SignInLimit).WithName("signIn.store");
        pages.MapPost("/sign-out", LeaveAsync).WithName("signOut");
    }

    /// <summary>Opens on the person's main work: selling for a cashier, products for a manager.</summary>
    private static IResult Home(HttpContext http)
    {
        var may = WebUser.Of(http).Permissions;
        return Results.Redirect(
            may.Contains(Permissions.WriteProducts) ? "/products"
            : may.Contains(Permissions.Sell) ? "/checkout"
            : "/products"
        );
    }

    private static async Task<IResult> ShowAsync(HttpContext http, NpgsqlDataSource source, CancellationToken ct)
    {
        if (WebUser.Find(http) is not null)
            return Results.Redirect("/");
        await using var db = await source.OpenConnectionAsync(ct);
        return Render(new SignInPage(await db.FirstAsync($"SELECT name FROM org ORDER BY id LIMIT 1", r => r.GetString(0), ct)));
    }

    private static async Task<IResult> SubmitAsync(
        SignInForm form,
        string? returnUrl,
        HttpContext http,
        WebSignIn signIn,
        CancellationToken ct
    )
    {
        if (string.IsNullOrWhiteSpace(form.Email) || string.IsNullOrEmpty(form.Password))
            throw new RuleException("MALFORMED", "Enter your email and password.");
        var (who, refused) = await signIn.SignInAsync(form.Email, form.Password, ct);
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
