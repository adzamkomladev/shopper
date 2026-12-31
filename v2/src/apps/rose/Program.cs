using Shopper.Application.Billing;
using Shopper.Application.Setup;
using Shopper.Persistence.Commands;
using Shopper.Server.Pages;
using Shopper.Server.Registers;
using Shopper.Server.Setup;

var builder = ShopperHost.Create(args);
var licence = Build.LicenceIssuer is { Length: > 0 } issuer
    ? new BoxLicence(
        issuer,
        builder.Configuration["SHOPPER_LICENCE_DIR"] ?? ".shopper/licence",
        builder.Configuration["SHOPPER_MACHINE_ID_FILE"] ?? "/etc/machine-id"
    )
    : null;
if (args is ["licence", ..])
{
    Environment.ExitCode = await LicenceInput.RunAsync(licence, args, builder.Configuration["SHOPPER_LICENCE_URL"]);
    return;
}
builder.AddPages();
var app = await ShopperHost.StartAsync(builder, HostRole.Box, licence);
if (args is ["setup"])
{
    Environment.ExitCode = await SetupInput.RunAsync(
        app.Services.GetRequiredService<CommandRunner>(),
        app.Lifetime.ApplicationStopping
    );
    return;
}
if (args.Contains("demo"))
{
    if (licence is not null)
    {
        Console.Error.WriteLine("Demo data is disabled on licensed boxes. Use setup for a new shop.");
        Environment.ExitCode = 1;
        return;
    }
    var made = await app.Services.GetRequiredService<DemoShop>().CreateAsync(Build.Version, default);
    // Aster reads this demo catalogue at /shop/makola from the same development database.
    if (made is { } shop && args.Contains("online"))
        await new DemoStorefront(app.Services.GetRequiredService<CommandRunner>()).OpenAsync(new(shop, Build.Version), default);
    Console.WriteLine(made is null ? "This database already has a shop." : "Makola Fresh Market is ready. Sign in as:");
    foreach (var person in made is null ? [] : DemoShop.People)
        Console.WriteLine($"  {person.Name, -14} {person.Email, -18} password {person.Password, -16} PIN {person.Pin}");
    return;
}

await app.ResumeAsync();
app.MapRegisterApi();
app.MapStaff();
app.Run();
