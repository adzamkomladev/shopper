using Npgsql;
using Shopper.Application.Archives;
using Shopper.Application.Billing;
using Shopper.Application.Fiscal;
using Shopper.Application.Setup;
using Shopper.Apps.Aster.Pages;
using Shopper.Apps.Aster.Registers;
using Shopper.Apps.Aster.Setup;
using Shopper.Persistence.Commands;

var builder = WebApplication.CreateSlimBuilder(
    // Published files sit beside the binary, wherever it is started from.
    // Settings are read once, at the start: a box needs no file watchers for them.
    new WebApplicationOptions { Args = ["--hostBuilder:reloadConfigOnChange=false", .. args], ContentRootPath = Paths.Content }
);
var database = builder.Configuration["SHOPPER_DATABASE"]
    ?? "Host=127.0.0.1;Port=55431;Database=shopper;Username=postgres;Password=dev";

// Request URLs can contain guest credentials. Keep diagnostics without recording bearer links.
builder.Logging.AddFilter("Microsoft.AspNetCore.Hosting.Diagnostics", LogLevel.Warning);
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
builder.AddShopper(database, licence);

var app = builder.Build();
await DatabaseStart.PrepareAsync(database, app.Lifetime.ApplicationStopping);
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
    // "demo online" also opens its public shop, at /shop/makola.
    if (made is { } shop && args.Contains("online"))
        await new DemoStorefront(app.Services.GetRequiredService<CommandRunner>()).OpenAsync(new(shop, Build.Version), default);
    Console.WriteLine(made is null ? "This database already has a shop." : "Makola Fresh Market is ready. Sign in as:");
    foreach (var person in made is null ? [] : DemoShop.People)
        Console.WriteLine($"  {person.Name, -14} {person.Email, -18} password {person.Password, -16} PIN {person.Pin}");
    return;
}

await app.Services.GetRequiredService<FiscalLane>().ResumeAsync(Build.Version, app.Lifetime.ApplicationStopping);
await app
    .Services.GetRequiredService<FiscalArchives>()
    .ResumeAsync(app.Services.GetRequiredService<NpgsqlDataSource>(), Build.Version, app.Lifetime.ApplicationStopping);
await BillingSchedule.ResumeAsync(
    app.Services.GetRequiredService<NpgsqlDataSource>(),
    app.Services.GetRequiredService<CommandRunner>(),
    Build.Version,
    app.Lifetime.ApplicationStopping,
    app.Services.GetRequiredService<BillingCheckout>()
);
app.UseShopper();
app.MapRegisterApi();
app.MapPages();
app.Run();

/// <summary>Visible to the tests, which start the real host.</summary>
public partial class Program;
