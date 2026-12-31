using System.Security.Cryptography;
using Microsoft.AspNetCore.SignalR;
using Npgsql;
using Shopper.Application.Verification;
using Shopper.Server.Live;
using Shopper.Server.Pages;
using Shopper.Server.Registers;

namespace Shopper.Server.Setup;

public static class Pipeline
{
    private const string Nonce = "csp-nonce";

    public static string NonceOf(HttpContext http) =>
        (string)(http.Items[Nonce] ??= Convert.ToBase64String(RandomNumberGenerator.GetBytes(16)));

    private static bool Public(PathString path) =>
        path.StartsWithSegments("/verify-registration")
        || path.StartsWithSegments("/statement")
        || path.StartsWithSegments("/accept-invitation")
        || path.StartsWithSegments("/signup")
        || path.StartsWithSegments("/shop");

    public static void UseShopper(this WebApplication app, HostRole role)
    {
        var storage =
            Uri.TryCreate(app.Configuration["SHOPPER_RECEIPTS_ENDPOINT"], UriKind.Absolute, out var bucket)
            && (bucket.Scheme == "https" || bucket.Scheme == "http" && bucket.IsLoopback)
                ? $" {bucket.Scheme}://{bucket.Authority}"
                : "";
        var development = app.Environment.IsDevelopment();
        var challenge = app.Services.GetRequiredService<ShopChallenge>().SiteKey is not null;
        if (role == HostRole.Storefront && app.Configuration["SHOPPER_SHOP_URL"] is { Length: > 0 } previous)
            ForwardStoreLinks(app, PublicServices.Endpoint(previous));
        app.Use(
            (http, next) =>
            {
                // Installed v1 registers use the origin directly. Use the same routing, limits and device authentication.
                var path = http.Request.Path;
                if (
                    path == "/licence/confirmations"
                    || path.StartsWithSegments("/sync")
                    || path.StartsWithSegments("/orgs")
                    || path.StartsWithSegments("/cashiers")
                    || path.StartsWithSegments("/devices")
                    || path.StartsWithSegments("/prices")
                )
                    http.Request.Path = "/api" + path;
                var headers = http.Response.Headers;
                headers.XContentTypeOptions = "nosniff";
                headers["Referrer-Policy"] = "same-origin";
                if (Public(http.Request.Path) || http.Request.Path.StartsWithSegments("/api/public"))
                {
                    headers.CacheControl = "private, no-store";
                    headers["Referrer-Policy"] = "no-referrer";
                }
                // Vite's dev server serves scripts from its own origin, so the policy is for published builds.
                if (!development)
                {
                    var widget =
                        challenge && http.Request.Path.StartsWithSegments("/shop") ? " https://challenges.cloudflare.com" : "";
                    headers.ContentSecurityPolicy =
                        $"default-src 'self'; script-src 'self' 'nonce-{NonceOf(http)}'{widget}; frame-src 'self'{widget}; style-src 'self' 'unsafe-inline'; "
                        + $"img-src 'self' data:; connect-src 'self' ws: wss:{storage}; frame-ancestors 'none'; base-uri 'self'; form-action 'self'";
                }
                return next(http);
            }
        );
        app.MapGet("/health", RegisterApi.HealthAsync);
        if (role == HostRole.Worker)
            return;
        var web = role is HostRole.Storefront or HostRole.Staff or HostRole.Admin or HostRole.Box;
        if (web)
        {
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
        }
        app.UseRouting();
        app.Use(
            async (http, next) =>
            {
                // A persistent socket can exhaust the worker's shutdown window. Tills reconnect by cursor.
                using var disconnect = http.GetEndpoint()?.Metadata.GetMetadata<HubMetadata>() is null
                    ? default
                    : app.Lifetime.ApplicationStopping.Register(http.Abort);
                await next(http);
            }
        );
        if (web)
            app.UseInertia();
        app.UseAuthentication();
        app.UseAuthorization();
        app.UseRateLimiter();
        // Tills carry their own credential in a header, which a hostile page cannot send, so only pages need the token.
        if (web)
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
                    if (role != HostRole.Storefront)
                        pages.UseWhen(http => !Public(http.Request.Path), staff => staff.Use(WebUser.LoadAsync));
                }
            );
        if (role is not (HostRole.Live or HostRole.Box))
            return;
        if (role == HostRole.Live)
            app.UseWhen(http => http.Request.Path.StartsWithSegments("/inertia-live"), staff => staff.Use(WebUser.LoadAsync));
        // A refused socket looks like a successful connection followed by an immediate close.
        // Refuse the negotiation instead so an unenrolled till backs off before opening the socket.
        app.UseWhen(
            http => http.Request.Path.StartsWithSegments("/hubs/store/negotiate"),
            live =>
                live.Use(
                    async (http, next) =>
                    {
                        var source = http.RequestServices.GetRequiredService<NpgsqlDataSource>();
                        if (await RegisterAuth.ResolveAsync(http, source, http.RequestAborted) is null)
                        {
                            http.Response.StatusCode = StatusCodes.Status401Unauthorized;
                            return;
                        }
                        await next(http);
                    }
                )
        );
        app.MapInertiaLiveHub();
        app.MapHub<StoreHub>("/hubs/store");
    }

    // V1 served /{shop} on its own domain. A signed review or order key must travel only to our configured site.
    private static void ForwardStoreLinks(WebApplication app, Uri previous)
    {
        var site = app.Services.GetRequiredService<PublicSite>().Storefront;
        if (site is null || site.Authority.Equals(previous.Authority, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Set SHOPPER_STOREFRONT_ORIGIN and a separate v1 storefront host.");
        app.Use(
            (http, next) =>
            {
                var request = http.Request;
                if (!previous.Authority.Equals(request.Host.Value, StringComparison.OrdinalIgnoreCase))
                    return next(http);
                http.Response.Headers.CacheControl = "private, no-store";
                http.Response.Headers["Referrer-Policy"] = "no-referrer";
                if (!HttpMethods.IsGet(request.Method) && !HttpMethods.IsHead(request.Method))
                    return Results.NotFound().ExecuteAsync(http);
                return Results
                    .Redirect(
                        $"{site.GetLeftPart(UriPartial.Authority)}/shop{request.Path.ToUriComponent()}{request.QueryString.ToUriComponent()}"
                    )
                    .ExecuteAsync(http);
            }
        );
    }
}
