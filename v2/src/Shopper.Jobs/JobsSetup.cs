using Microsoft.Extensions.DependencyInjection;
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
            r.AddJob<DeliverStatement>();
            r.AddHandler<DeliverStatement, StatementHandler>();
            r.AddJob<BillingMail>();
            r.AddHandler<BillingMail, BillingMailHandler>();
            r.AddJob<OrderMail>();
            r.AddHandler<OrderMail, OrderMailHandler>();
            r.AddJob<ShopCode>();
            r.AddHandler<ShopCode, ShopCodeHandler>();
            r.AddJob<IdentityCode>();
            r.AddHandler<IdentityCode, IdentityCodeHandler>();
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
