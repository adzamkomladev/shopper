using Shopper.Server.Registers;
using Shopper.Server.Setup;

var builder = ShopperHost.Create(args);

var app = await ShopperHost.StartAsync(builder, HostRole.Api);
app.MapRegisterApi();
app.Run();
