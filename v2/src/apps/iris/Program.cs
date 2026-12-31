using Shopper.Server.Pages;
using Shopper.Server.Setup;

var builder = ShopperHost.Create(args);
builder.AddPages();
var app = await ShopperHost.StartAsync(builder, HostRole.Staff);
app.MapStaff();
app.Run();
