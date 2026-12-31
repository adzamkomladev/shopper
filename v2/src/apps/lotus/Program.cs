using Shopper.Server.Setup;

var builder = ShopperHost.Create(args);

var app = await ShopperHost.StartAsync(builder, HostRole.Worker);
await app.ResumeAsync();
app.Run();
