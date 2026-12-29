using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Runwick;
using Runwick.Postgres;
using Shopper.Application.Access;
using Shopper.Application.Archives;
using Shopper.Application.Billing;
using Shopper.Application.Orders;
using Shopper.Application.Payments;
using Shopper.Application.Reports;
using Shopper.Application.Verification;
using Shopper.Application.Workflows;
using Shopper.Persistence.Commands;

namespace Shopper.Jobs;

public static class JobsSetup
{
    /// <summary>The worker runs inside the host that calls this. A box has one process, so nothing else picks up its jobs.</summary>
    public static void AddShopperJobs(this IServiceCollection services, string connectionString)
    {
        services.AddSingleton<IJobOutbox, RunwickOutbox>();
        services.AddSingleton<OrderHolds>();
        services.AddSingleton<OrderRefunds>();
        services.AddSingleton<MomoGateways>();
        services.AddSingleton<OrderPayments>();
        services.AddSingleton<OrderPrompts>();
        services.AddSingleton<CaseFlow, BillingFlow>();
        services.AddSingleton<CaseFlow, RenewalFlow>();
        services.AddSingleton<CaseFlow, OrderPaymentFlow>();
        services.AddSingleton<CaseFlow, OrderReviewFlow>();
        services.AddSingleton<ApprovalRequests>();
        services.AddSingleton<StoreDays>();
        services.AddSingleton<DailyAnchor>();
        services.AddSingleton<StatementSchedule>();
        services.AddSingleton<CaseFlow>(s => s.GetRequiredService<StatementSchedule>());
        services.AddSingleton<CaseFlow, KycFlow>();
        services.AddSingleton<CaseFlow, KybFlow>();
        services.AddSingleton<CaseFlow, SignupFlow>();
        services.AddSingleton<CaseFlow, TradingFlow>();
        services.AddSingleton<CaseFlow, InvitationFlow>();
        services.AddSingleton<CaseFlow, RegistrationLinkFlow>();
        services.AddSingleton<ArchiveExports>();
        services.AddSingleton<ImportPreflight>();
        services.AddSingleton<FiscalArchives>();
        services.AddRunwick(r =>
        {
            r.Application("shopper");
            r.UsePostgres(connectionString);
            r.AddJob<ReturnOrderPayment>();
            r.AddJob<CollectOrder>();
            r.AddHandler<CollectOrder, CollectOrderHandler>();
            r.AddHandler<ReturnOrderPayment, ReturnOrderHandler>();
            r.AddWorkflow<OrderRefundFlow, OrderRefundFlowHandler>();
            r.AddJob<OrderText>();
            r.AddHandler<OrderText, OrderTextHandler>();
            r.AddJob<OrderMail>();
            r.AddHandler<OrderMail, OrderMailHandler>();
            r.AddJob<ShopCode>();
            r.AddHandler<ShopCode, ShopCodeHandler>();
            r.AddJob<VerificationMail>();
            r.AddHandler<VerificationMail, VerificationHandler>();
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
            r.AddJob<OrderMovedJob>();
            r.AddHandler<OrderMovedJob, OrderMovedHandler>();
            r.AddWorkflow<OnlineOrder, OnlineOrderHandler>();
            r.AddJob<WakeFiscalJob>();
            r.AddHandler<WakeFiscalJob, WakeFiscalHandler>();
            r.AddWorkflow<FiscalStore, FiscalStoreHandler>();
            r.AddJob<ApprovalMovedJob>();
            r.AddHandler<ApprovalMovedJob, ApprovalMovedHandler>();
            r.AddWorkflow<ApprovalFlow, ApprovalHandler>();
            r.AddJob<CaseMovedJob>();
            r.AddHandler<CaseMovedJob, CaseMovedHandler>();
            r.AddWorkflow<CaseWorkflow, CaseWorkflowHandler>();
            r.AddJob<StartDayJob>();
            r.AddHandler<StartDayJob, StartDayHandler>();
            r.AddWorkflow<StoreDayFlow, StoreDayHandler>();
            r.AddWorkflow<AnchorFlow, AnchorHandler>();
            r.AddJob<StartExportJob>();
            r.AddHandler<StartExportJob, StartExportHandler>();
            r.AddWorkflow<ExportFlow, ExportFlowHandler>();
            r.AddJob<CheckImportJob>();
            r.AddHandler<CheckImportJob, CheckImportHandler>();
            r.AddWorkflow<PreflightFlow, PreflightHandler>();
            r.AddJob<ArchiveHourJob>();
            r.AddHandler<ArchiveHourJob, ArchiveHourHandler>();
            r.AddWorkflow<ArchiveHour, FiscalArchiveHandler>();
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
            OrderCollection c => Jobs.StageAsync(
                new CollectOrder(c.OrgId, c.Order, c.Payment, c.Verify),
                transaction,
                cancellationToken: ct
            ),
            OrderRefundDue r => Jobs.StageAsync(new ReturnOrderPayment(r.OrgId, r.Refund), transaction, cancellationToken: ct),
            OrderTextDue t => Jobs.StageAsync(new OrderText(t.OrgId, t.OrderId, t.Review), transaction, cancellationToken: ct),
            OrderConfirmed o => Jobs.StageAsync(new OrderMail(o.OrgId, o.OrderId), transaction, cancellationToken: ct),
            ShopCodeRequested s => Jobs.StageAsync(new ShopCode(s.OrgId, s.Login, s.Send), transaction, cancellationToken: ct),
            VerificationRequested v => Jobs.StageAsync(
                new VerificationMail(v.OrgId, v.RequestId),
                transaction,
                cancellationToken: ct
            ),
            ExportRequested e => Jobs.StageAsync(new StartExportJob(e.OrgId, e.JobId), transaction, cancellationToken: ct),
            ImportCheckRequested i => Jobs.StageAsync(
                new CheckImportJob(i.OrgId, i.ImportId, i.RequestId),
                transaction,
                cancellationToken: ct
            ),
            FiscalHourDue f => Jobs.StageAsync(
                new ArchiveHourJob(f.OrgId, f.StoreId, f.Hour),
                transaction,
                cancellationToken: ct
            ),
            DayScheduled d => Jobs.StageAsync(new StartDayJob(d.OrgId, d.StoreId, d.Day), transaction, cancellationToken: ct),
            CaseMoved c => Jobs.StageAsync(
                new CaseMovedJob(c.OrgId, c.Kind, c.Id, c.Key, c.Wake),
                transaction,
                cancellationToken: ct
            ),
            ApprovalMoved a => Jobs.StageAsync(
                new ApprovalMovedJob(a.OrgId, a.Id, a.ExpiresAt, a.Decided),
                transaction,
                cancellationToken: ct
            ),
            FiscalQueued f => Jobs.StageAsync(new WakeFiscalJob(f.OrgId, f.StoreId), transaction, cancellationToken: ct),
            OrderMoved o => Jobs.StageAsync(new OrderMovedJob(o.OrgId, o.OrderId), transaction, cancellationToken: ct),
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
