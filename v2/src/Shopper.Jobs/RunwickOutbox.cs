using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Runwick;
using Runwick.Postgres;
using Shopper.Application.Billing;
using Shopper.Application.Reports;
using Shopper.Persistence.Commands;

namespace Shopper.Jobs;

internal sealed class RunwickOutbox(IServiceProvider services) : IJobOutbox
{
    // Resolved on use: the dispatcher needs the worker's setup, and the worker needs the commands this serves.
    private IPostgresJobDispatcher Jobs => services.GetRequiredService<IPostgresJobDispatcher>();

    public Task StageAsync(Job job, NpgsqlTransaction transaction, CancellationToken ct) =>
        job switch
        {
            StatementDue s => Jobs.StageAsync(new DeliverStatement(s.OrgId, s.Delivery), transaction, cancellationToken: ct),
            BillingNotice b => Jobs.StageAsync(
                new BillingMail(b.OrgId, b.Delivery, b.Owner, b.Bill, b.Kind),
                transaction,
                cancellationToken: ct
            ),
            OrderCollection c => Jobs.StageAsync(
                new CollectOrder(c.OrgId, c.Order, c.Payment, c.Verify),
                transaction,
                cancellationToken: ct
            ),
            OrderRefundDue r => Jobs.StageAsync(new ReturnOrderPayment(r.OrgId, r.Refund), transaction, cancellationToken: ct),
            OrderTextDue t => Jobs.StageAsync(
                new OrderText(t.OrgId, t.OrderId, t.Review, t.Status),
                transaction,
                cancellationToken: ct
            ),
            OrderConfirmed o => Jobs.StageAsync(new OrderMail(o.OrgId, o.OrderId), transaction, cancellationToken: ct),
            ShopCodeRequested s => Jobs.StageAsync(new ShopCode(s.OrgId, s.Login, s.Send), transaction, cancellationToken: ct),
            IdentityCodeRequested s => Jobs.StageAsync(
                new IdentityCode(s.OrgId, s.Case, s.Send),
                transaction,
                cancellationToken: ct
            ),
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
