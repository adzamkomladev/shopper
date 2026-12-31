using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Runwick.Postgres.Migrations;
using Shopper.Application.Catalogue;
using Shopper.Application.Customers;
using Shopper.Application.Payments;
using Shopper.Application.Workflows;
using Shopper.Jobs;
using Shopper.Persistence.Commands;

namespace Shopper.Tests.Support;

/// <summary>The real worker and workflows in this process, with a payment's three minutes shortened.</summary>
public sealed class MomoWorker(IHost host) : IAsyncDisposable
{
    public MomoPayments Payments => host.Services.GetRequiredService<MomoPayments>();
    public MomoUpdates Updates => host.Services.GetRequiredService<MomoUpdates>();
    public MomoRefunds Refunds => host.Services.GetRequiredService<MomoRefunds>();
    public CommandRunner Commands => host.Services.GetRequiredService<CommandRunner>();

    public T Get<T>()
        where T : CaseFlow => host.Services.GetServices<CaseFlow>().OfType<T>().Single();

    public static async Task<MomoWorker> StartAsync(Database database, FakePaystack paystack, params double[] checks)
    {
        await RunwickPostgresMigrations.MigrateAsync(database.ConnectionString);
        var builder = Host.CreateEmptyApplicationBuilder(null);
        var services = builder.Services;
        services.AddSingleton(NpgsqlDataSource.Create(database.ConnectionString));
        services.AddSingleton<CommandRunner>();
        services.AddSingleton(new AppVersion("test"));
        services.AddSingleton<Prices>();
        services.AddSingleton<AccountUpkeep>();
        services.AddSingleton(paystack.Settings);
        services.AddSingleton<IMomoProvider, Paystack>();
        services.AddSingleton<MomoPayments>();
        services.AddSingleton<MomoUpdates>();
        services.AddSingleton<MomoRefunds>();
        services.AddSingleton(
            new MomoTimes([.. checks.Select(TimeSpan.FromSeconds)], TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1))
        );
        services.AddSingleton<ILivePublisher, Silent>();
        services.AddShopperJobs(database.ConnectionString);
        var host = builder.Build();
        await host.StartAsync();
        return new MomoWorker(host);
    }

    /// <summary>What a command would have staged.</summary>
    public Task StageAsync(Job job) => Commands.RunAsync("test", new CommandContext(job.OrgId, "test"), scope =>
        {
            scope.Stage(job);
            return Task.FromResult(new Outcome<bool>(true, null));
        });

    public async ValueTask DisposeAsync()
    {
        await host.StopAsync();
        host.Dispose();
    }

    private sealed class Silent : ILivePublisher
    {
        public Task PublishAsync(StoreChanged change, CancellationToken ct) => Task.CompletedTask;
    }
}
