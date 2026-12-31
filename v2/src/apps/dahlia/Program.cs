using Shopper.Apps.Dahlia.Pages;
using Shopper.Server.Pages;
using Shopper.Server.Setup;

var builder = ShopperHost.Create(args);
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.TypeInfoResolverChain.Insert(0, PagesJson.Default));
builder.AddPages(o =>
{
    o.TypeScript.Page<SignInPage>();
    o.TypeScript.Page<OperatorPage>();
});
var app = await ShopperHost.StartAsync(builder, HostRole.Admin);
var pages = app.MapGroup("").AddEndpointFilter(PageFilters.ShowRefusal);
pages.MapSignIn(admin: true);
pages.MapOperators();
app.Run();
