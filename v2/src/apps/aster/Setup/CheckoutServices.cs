using Npgsql;
using Shopper.Application.Checkout;
using Shopper.Application.Payments;
using Shopper.Persistence.Commands;

namespace Shopper.Apps.Aster.Setup;

internal static class CheckoutServices
{
    internal static void AddCheckout(this IServiceCollection services)
    {
        services.AddSingleton(s => new BrowserPricing(
            s.GetRequiredService<CommandRunner>(),
            s.GetRequiredService<NpgsqlDataSource>(),
            Build.Version
        ));
        services.AddSingleton(s => new BrowserCheckout(s.GetRequiredService<CommandRunner>(), Build.Version));
        services.AddSingleton(s => new BrowserCounter(s.GetRequiredService<CommandRunner>(), Build.Version));
        services.AddSingleton(s => new BrowserCharge(
            s.GetRequiredService<CommandRunner>(),
            s.GetRequiredService<MomoPayments>(),
            Build.Version
        ));
        services.AddSingleton(s => new BrowserRefunds(
            s.GetRequiredService<CommandRunner>(),
            s.GetRequiredService<NpgsqlDataSource>(),
            Build.Version
        ));
        services.AddSingleton(s => new BrowserShifts(s.GetRequiredService<CommandRunner>(), Build.Version));
        services.AddSingleton(s => new BrowserShiftClose(
            s.GetRequiredService<CommandRunner>(),
            s.GetRequiredService<NpgsqlDataSource>(),
            Build.Version
        ));
    }
}
