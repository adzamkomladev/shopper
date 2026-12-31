using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Shopper.Application.Verification;
using Shopper.Apps.Aster.Setup;

namespace Shopper.Apps.Aster.Pages;

public sealed record SignupPage(string Offer) : IInertiaPage
{
    public static string Component => "signup/start";
}

public sealed record SentPage : IInertiaPage
{
    public static string Component => "signup/sent";
}

public sealed record FinishPage(Guid Id, string Token, Candidate Owner) : IInertiaPage
{
    public static string Component => "signup/finish";
}

public sealed record FinishForm(string? Token, string? Password, string? ShopCode = null);

internal static class Signup
{
    public static void MapSignup(this IEndpointRouteBuilder pages)
    {
        var registration = pages
            .MapGroup("")
            .AddEndpointFilter(
                async (invocation, next) =>
                    invocation.HttpContext.RequestServices.GetRequiredService<PublicSite>().CanRegister
                        ? await next(invocation)
                        : Results.NotFound()
            );
        registration.MapGet("/verify-registration", PreviewAsync);
        var signup = registration.MapGroup("/signup");
        signup.MapGet("", (string? offer) => Render(new SignupPage(offer == "box" ? "box" : "cloud"))).WithName("signup");
        signup.MapPost("", StartAsync).WithName("signup.start").RequireRateLimiting(Services.OrderLimit);
        signup.MapGet("/sent", () => Render(new SentPage())).WithName("signup.sent");
        signup.MapGet("/{id:guid}", PreviewAsync).WithName("signup.preview");
        signup.MapPost("/{id:guid}", FinishAsync).WithName("signup.finish").RequireRateLimiting(Services.SignInLimit);
    }

    private static async Task<IResult> StartAsync(SignupForm form, Registration registration, CancellationToken ct)
    {
        await registration.StartAsync(form, Build.Version, ct);
        return Results.Redirect("/signup/sent");
    }

    private static async Task<IResult> PreviewAsync(Guid id, string? token, Registration registration, CancellationToken ct) =>
        await registration.PreviewAsync(id, token, ct) is { } owner
            ? Render(new FinishPage(id, token!, owner))
            : Results.NotFound();

    private static async Task<IResult> FinishAsync(
        Guid id,
        FinishForm form,
        HttpContext http,
        Registration registration,
        CancellationToken ct
    )
    {
        var owner = await registration.CompleteAsync(id, form.Token, form.Password, form.ShopCode, Build.Version, ct);
        if (owner is null)
            return Results.NotFound();
        await http.SignInAsync(WebUser.Principal(owner.Identity, CookieAuthenticationDefaults.AuthenticationScheme));
        return Results.Redirect(owner.Box ? "/billing/licence" : "/products");
    }
}
