using Microsoft.Extensions.Caching.Memory;
using Shopper.Apps.Aster.Pages;
using Shopper.Server.Pages;
using Shopper.Server.Setup;
using ZiggyCreatures.Caching.Fusion;

var builder = ShopperHost.Create(args);
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.TypeInfoResolverChain.Insert(0, PagesJson.Default));
builder
    .Services.AddFusionCache()
    .WithMemoryCache(_ => new MemoryCache(new MemoryCacheOptions { SizeLimit = 64 * 1024 * 1024 }))
    .WithOptions(options => options.TagsDefaultEntryOptions.Size = 1);
builder.Services.AddSingleton<IInertiaCacheStore, RenderStore>();
builder.Services.AddSingleton<ShopTraffic>();
builder.Services.AddHostedService<ShopWarmer>();
builder.AddPages(o =>
{
    o.Ssr.UseQuickJs(options => options.Workers = 1);
    var cache = o.Ssr.Cache;
    cache.PrewarmConcurrency = 1;
    cache.AutoPrewarm = true;
    cache.PrewarmPaths.Add("/");
    o.TypeScript.AddGeneratedPages();
});
var app = await ShopperHost.StartAsync(builder, HostRole.Storefront);
app.MapGet("/health/ssr", (IInertiaSsrPrewarmDiagnostics diagnostics, ShopTraffic traffic, HttpContext http) =>
{
    http.Response.Headers.CacheControl = "no-store";
    http.Response.Headers["X-Shopper-Popular-Shops"] = traffic.PopularCount.ToString(
        System.Globalization.CultureInfo.InvariantCulture
    );
    var targets = diagnostics.GetStatus();
    return targets.Count > 0 && targets.All(target => target.Confirmed)
        ? Results.Ok()
        : Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
});
var pages = app.MapGroup("").AddEndpointFilter(PageFilters.ShowRefusal);
pages.MapGet("/", LandingPage.ShowAsync).AddEndpointFilter(ShopVisit.CachePublicPage).WithName("home");
pages.MapShop();
app.Run();
