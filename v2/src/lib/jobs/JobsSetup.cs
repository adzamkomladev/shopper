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
    /// <summary>Register the job producer and, in a box or a dedicated worker host, the consumers.</summary>
    public static void AddShopperJobs(this IServiceCollection services, string connectionString, bool worker = true)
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
            r.AddJob<OrderText>();
            r.AddJob<DeliverStatement>();
            r.AddJob<BillingMail>();
            r.AddJob<OrderMail>();
            r.AddJob<ShopCode>();
            r.AddJob<IdentityCode>();
            r.AddJob<VerificationMail>();
            r.AddJob<StoreChangedJob>();
            r.AddJob<OpenPriceWindowJob>();
            r.AddJob<WakeAccountJob>();
            r.AddJob<MomoMovedJob>();
            r.AddJob<MomoRefundMovedJob>();
            r.AddJob<RefreshSettlementJob>();
            r.AddJob<OrderMovedJob>();
            r.AddJob<WakeFiscalJob>();
            r.AddJob<ApprovalMovedJob>();
            r.AddJob<CaseMovedJob>();
            r.AddJob<StartDayJob>();
            r.AddJob<StartExportJob>();
            r.AddJob<CheckImportJob>();
            r.AddJob<ArchiveHourJob>();
            if (worker)
                AddWorker(r);
        });
    }

    private static void AddWorker(RunwickBuilder r)
    {
        r.AddHandler<CollectOrder, CollectOrderHandler>();
        r.AddHandler<ReturnOrderPayment, ReturnOrderHandler>();
        r.AddWorkflow<OrderRefundFlow, OrderRefundFlowHandler>();
        r.AddHandler<OrderText, OrderTextHandler>();
        r.AddHandler<DeliverStatement, StatementHandler>();
        r.AddHandler<BillingMail, BillingMailHandler>();
        r.AddHandler<OrderMail, OrderMailHandler>();
        r.AddHandler<ShopCode, ShopCodeHandler>();
        r.AddHandler<IdentityCode, IdentityCodeHandler>();
        r.AddHandler<VerificationMail, VerificationHandler>();
        r.AddHandler<StoreChangedJob, StoreChangedHandler>();
        r.AddHandler<OpenPriceWindowJob, OpenPriceWindowHandler>();
        r.AddWorkflow<PriceWindow, PriceWindowHandler>();
        r.AddHandler<WakeAccountJob, WakeAccountHandler>();
        r.AddWorkflow<CustomerAccount, CustomerAccountHandler>();
        r.AddHandler<MomoMovedJob, MomoMovedHandler>();
        r.AddWorkflow<MomoPayment, MomoPaymentHandler>();
        r.AddHandler<MomoRefundMovedJob, MomoRefundMovedHandler>();
        r.AddWorkflow<MomoRefundFlow, MomoRefundFlowHandler>();
        r.AddHandler<RefreshSettlementJob, RefreshSettlementHandler>();
        r.AddWorkflow<SettlementFlow, SettlementFlowHandler>();
        r.AddHandler<OrderMovedJob, OrderMovedHandler>();
        r.AddWorkflow<OnlineOrder, OnlineOrderHandler>();
        r.AddHandler<WakeFiscalJob, WakeFiscalHandler>();
        r.AddWorkflow<FiscalStore, FiscalStoreHandler>();
        r.AddHandler<ApprovalMovedJob, ApprovalMovedHandler>();
        r.AddWorkflow<ApprovalFlow, ApprovalHandler>();
        r.AddHandler<CaseMovedJob, CaseMovedHandler>();
        r.AddWorkflow<CaseWorkflow, CaseWorkflowHandler>();
        r.AddHandler<StartDayJob, StartDayHandler>();
        r.AddWorkflow<StoreDayFlow, StoreDayHandler>();
        r.AddWorkflow<AnchorFlow, AnchorHandler>();
        r.AddHandler<StartExportJob, StartExportHandler>();
        r.AddWorkflow<ExportFlow, ExportFlowHandler>();
        r.AddHandler<CheckImportJob, CheckImportHandler>();
        r.AddWorkflow<PreflightFlow, PreflightHandler>();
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
    }
}
