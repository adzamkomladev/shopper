using Npgsql;
using Shopper.Application.Archives;
using Shopper.Application.Billing;
using Shopper.Application.Fiscal;
using Shopper.Persistence.Commands;

namespace Shopper.Server.Setup;

public enum HostRole
{
    Box,
    Api,
    Worker,
    Live,
    Staff,
    Admin,
    Storefront,
}

public sealed record ServerMode(HostRole Role);

public static class ShopperHost
{
    public static WebApplicationBuilder Create(string[] args)
    {
        var builder = WebApplication.CreateSlimBuilder(
            // Published files sit beside the binary, wherever it is started from.
            // Settings are read once, at the start: a box needs no file watchers for them.
            new WebApplicationOptions
            {
                Args = ["--hostBuilder:reloadConfigOnChange=false", .. args],
                ContentRootPath = Paths.Content,
            }
        );
        // Request URLs can contain guest credentials. Keep diagnostics without recording bearer links.
        builder.Logging.AddFilter("Microsoft.AspNetCore.Hosting.Diagnostics", LogLevel.Warning);
        return builder;
    }

    public static async Task<WebApplication> StartAsync(WebApplicationBuilder builder, HostRole role, BoxLicence? licence = null)
    {
        var database = builder.Configuration["SHOPPER_DATABASE"]
            ?? "Host=127.0.0.1;Port=55431;Database=shopper;Username=postgres;Password=dev";

        builder.Services.AddSingleton(new ServerMode(role));
        builder.AddShopper(database, role, licence);
        var app = builder.Build();
        await DatabaseStart.PrepareAsync(database, app.Lifetime.ApplicationStopping);
        app.UseShopper(role);
        return app;
    }

    public static async Task ResumeAsync(this WebApplication app)
    {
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
    }
}
