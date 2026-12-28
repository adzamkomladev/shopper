using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Runwick;
using Runwick.Postgres;
using Shopper.Persistence.Commands;

namespace Shopper.Jobs;

public static class JobsSetup
{
    /// <summary>The worker runs inside the host that calls this. A box has one process, so nothing else picks up its jobs.</summary>
    public static void AddShopperJobs(this IServiceCollection services, string connectionString)
    {
        services.AddSingleton<IJobOutbox, RunwickOutbox>();
        services.AddRunwick(r =>
        {
            r.Application("shopper");
            r.UsePostgres(connectionString);
            r.AddJob<StoreChangedJob>();
            r.AddHandler<StoreChangedJob, StoreChangedHandler>();
            r.AddJob<OpenPriceWindowJob>();
            r.AddHandler<OpenPriceWindowJob, OpenPriceWindowHandler>();
            r.AddWorkflow<PriceWindow, PriceWindowHandler>();
            r.AddWorker(w =>
                w.Pool("main", p => p.Queues("default").FixedConcurrency(4))
                    .Configure(o =>
                    {
                        // After a power cut the restarted box waits out the lost lease, so keep it short. Jobs here are brief.
                        o.LeaseDuration = TimeSpan.FromSeconds(30);
                        o.RenewalInterval = TimeSpan.FromSeconds(5);
                        o.RenewalJitter = TimeSpan.FromSeconds(1);
                    })
            );
        });
    }
}

/// <summary>Writes jobs through the command's own transaction.</summary>
internal sealed class RunwickOutbox(IServiceProvider services) : IJobOutbox
{
    // Resolved on use: the dispatcher needs the worker's setup, and the worker needs the commands this serves.
    private IPostgresJobDispatcher Jobs => services.GetRequiredService<IPostgresJobDispatcher>();

    public Task StageAsync(StoreChanged change, NpgsqlTransaction transaction, CancellationToken ct) =>
        Jobs.StageAsync(
            new StoreChangedJob(change.OrgId, change.StoreId, change.Topic, change.Head),
            transaction,
            cancellationToken: ct
        );

    public Task StartPriceWindowAsync(
        Guid orgId,
        Guid priceId,
        DateTimeOffset startsAt,
        NpgsqlTransaction transaction,
        CancellationToken ct
    ) => Jobs.StageAsync(new OpenPriceWindowJob(orgId, priceId, startsAt), transaction, cancellationToken: ct);
}
