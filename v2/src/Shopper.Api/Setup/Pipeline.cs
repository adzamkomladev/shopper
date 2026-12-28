using System.Security.Cryptography;
using Shopper.Api.Live;
using Shopper.Api.Pages;

namespace Shopper.Api.Setup;

internal static class Pipeline
{
    private const string Nonce = "csp-nonce";

    public static string NonceOf(HttpContext http) =>
        (string)(http.Items[Nonce] ??= Convert.ToBase64String(RandomNumberGenerator.GetBytes(16)));

    public static void UseShopper(this WebApplication app)
    {
        var development = app.Environment.IsDevelopment();
        app.Use(
            (http, next) =>
            {
                var headers = http.Response.Headers;
                headers.XContentTypeOptions = "nosniff";
                headers["Referrer-Policy"] = "same-origin";
                // Vite's dev server serves scripts from its own origin, so the policy is for published builds.
                if (!development)
                    headers.ContentSecurityPolicy =
                        $"default-src 'self'; script-src 'self' 'nonce-{NonceOf(http)}'; style-src 'self' 'unsafe-inline'; "
                        + "img-src 'self' data:; connect-src 'self' ws: wss:; frame-ancestors 'none'; base-uri 'self'; form-action 'self'";
                return next(http);
            }
        );
        app.UseStaticFiles(
            new StaticFileOptions
            {
                OnPrepareResponse = file =>
                {
                    // Vite names built files by their content.
                    if (file.Context.Request.Path.StartsWithSegments("/build/assets"))
                        file.Context.Response.Headers.CacheControl = "public, max-age=31536000, immutable";
                },
            }
        );
        app.UseInertiaErrorPages();
        app.UseRouting();
        app.UseInertia();
        app.UseAuthentication();
        app.UseAuthorization();
        app.UseRateLimiter();
        // Tills carry their own credential in a header, which a hostile page cannot send, so only pages need the token.
        app.UseWhen(
            http => !http.Request.Path.StartsWithSegments("/api") && !http.Request.Path.StartsWithSegments("/hubs"),
            pages =>
            {
                pages.UseInertiaAntiforgery(o =>
                {
                    o.CookieRefresh = XsrfCookieRefresh.Lazy;
                    o.OnRejected = (_, _) =>
                        Back("/")
                            .WithErrors(
                                new Dictionary<string, string> { ["form"] = "This page was open too long. Try that again." }
                            );
                });
                pages.Use(WebUser.LoadAsync);
            }
        );
        app.MapInertiaLiveHub();
        app.MapHub<StoreHub>("/hubs/store");
    }
}
