using Shopper.Server.Setup;

var builder = ShopperHost.Create(args);
builder.Services.AddInertia();
var app = await ShopperHost.StartAsync(builder, HostRole.Live);

app.Run();
