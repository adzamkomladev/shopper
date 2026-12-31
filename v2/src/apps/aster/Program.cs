using Shopper.Apps.Aster.Pages;
using Shopper.Server.Pages;
using Shopper.Server.Setup;

var builder = ShopperHost.Create(args);
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.TypeInfoResolverChain.Insert(0, PagesJson.Default));
builder.AddPages(o =>
{
    o.Ssr.UseV8(options => options.Workers = builder.Configuration.GetValue("SHOPPER_SSR_WORKERS", 4));
    o.TypeScript.AddGeneratedPages();
});
var app = await ShopperHost.StartAsync(builder, HostRole.Storefront);
var pages = app.MapGroup("").AddEndpointFilter(PageFilters.ShowRefusal);
pages.MapGet("/", LandingPage.ShowAsync).WithName("home");
pages.MapShop();
app.Run();
