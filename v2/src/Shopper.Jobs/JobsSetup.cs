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
            r.AddJob<WakeAccountJob>();
            r.AddHandler<WakeAccountJob, WakeAccountHandler>();
            r.AddWorkflow<CustomerAccount, CustomerAccountHandler>();
            r.AddJob<MomoMovedJob>();
            r.AddHandler<MomoMovedJob, MomoMovedHandler>();
            r.AddWorkflow<MomoPayment, MomoPaymentHandler>();
            r.AddJob<MomoRefundMovedJob>();
            r.AddHandler<MomoRefundMovedJob, MomoRefundMovedHandler>();
            r.AddWorkflow<MomoRefundFlow, MomoRefundFlowHandler>();
            r.AddJob<RefreshSettlementJob>();
            r.AddHandler<RefreshSettlementJob, RefreshSettlementHandler>();
            r.AddWorkflow<SettlementFlow, SettlementFlowHandler>();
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

    public Task StageAsync(Job job, NpgsqlTransaction transaction, CancellationToken ct) =>
        job switch
        {
            SettlementRequested s => Jobs.StageAsync(
                new RefreshSettlementJob(s.OrgId, s.Day, s.RequestId),
                transaction,
                cancellationToken: ct
            ),
            StoreChanged c => Jobs.StageAsync(
                new StoreChangedJob(c.OrgId, c.StoreId, c.Topic, c.Head),
                transaction,
                cancellationToken: ct
            ),
            PriceScheduled p => Jobs.StageAsync(
                new OpenPriceWindowJob(p.OrgId, p.PriceId, p.StartsAt),
                transaction,
                cancellationToken: ct
            ),
            AccountDue a => Jobs.StageAsync(new WakeAccountJob(a.OrgId, a.CustomerId), transaction, cancellationToken: ct),
            MomoMoved m => Jobs.StageAsync(new MomoMovedJob(m.OrgId, m.Reference, m.Message), transaction, cancellationToken: ct),
            MomoRefundMoved m => Jobs.StageAsync(
                new MomoRefundMovedJob(m.OrgId, m.Id, m.Settled),
                transaction,
                cancellationToken: ct
            ),
            _ => throw new ArgumentOutOfRangeException(nameof(job), job, "No handler for this job."),
        };
}
