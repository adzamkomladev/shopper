using Shopper.Apps.Aster.Pages;
using Shopper.Server.Pages;
using Shopper.Server.Setup;

var builder = ShopperHost.Create(args);
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.TypeInfoResolverChain.Insert(0, PagesJson.Default));
builder.AddPages(o =>
{
    var renderer = builder.Configuration["SHOPPER_SSR_URL"];
    if (!string.IsNullOrWhiteSpace(renderer))
        o.Ssr.Urls.Add(renderer);
    if (builder.Environment.IsDevelopment() || !string.IsNullOrWhiteSpace(renderer))
        o.Ssr.Mode = SsrMode.Preferred;
    o.TypeScript.AddGeneratedPages();
});
var app = await ShopperHost.StartAsync(builder, HostRole.Storefront);
var pages = app.MapGroup("").AddEndpointFilter(PageFilters.ShowRefusal);
pages.MapGet("/", LandingPage.ShowAsync).WithName("home");
pages.MapShop();
app.Run();
