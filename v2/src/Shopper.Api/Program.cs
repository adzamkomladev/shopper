using Npgsql;
using Shopper.Api.Pages;
using Shopper.Api.Registers;
using Shopper.Api.Setup;
using Shopper.Application.Archives;
using Shopper.Application.Fiscal;
using Shopper.Application.Setup;

var builder = WebApplication.CreateSlimBuilder(
    // Published files sit beside the binary, wherever it is started from.
    // Settings are read once, at the start: a box needs no file watchers for them.
    new WebApplicationOptions { Args = ["--hostBuilder:reloadConfigOnChange=false", .. args], ContentRootPath = Paths.Content }
);
var database = builder.Configuration["SHOPPER_DATABASE"]
    ?? "Host=127.0.0.1;Port=55431;Database=shopper;Username=postgres;Password=dev";
builder.AddShopper(database);

var app = builder.Build();
await DatabaseStart.PrepareAsync(database, app.Lifetime.ApplicationStopping);
if (args.Contains("demo"))
{
    var made = await app.Services.GetRequiredService<DemoShop>().CreateAsync(Build.Version, default);
    Console.WriteLine(made is null ? "This database already has a shop." : "Makola Fresh Market is ready. Sign in as:");
    foreach (var person in made is null ? [] : DemoShop.People)
        Console.WriteLine($"  {person.Name, -14} {person.Email, -18} password {person.Password, -16} PIN {person.Pin}");
    return;
}

await app.Services.GetRequiredService<FiscalLane>().ResumeAsync(Build.Version, app.Lifetime.ApplicationStopping);
await app
    .Services.GetRequiredService<FiscalArchives>()
    .ResumeAsync(app.Services.GetRequiredService<NpgsqlDataSource>(), Build.Version, app.Lifetime.ApplicationStopping);
app.UseShopper();
app.MapRegisterApi();
app.MapPages();
app.Run();

/// <summary>Visible to the tests, which start the real host.</summary>
public partial class Program;
