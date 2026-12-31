using Runwick;
using Shopper.Application.Orders;

namespace Shopper.Jobs;

[JobName("order.collect")]
public sealed record CollectOrder(Guid OrgId, Guid Order, Guid Payment, bool Verify) : IQueueJob;

internal sealed class CollectOrderHandler(OrderPayments payments, OrderPrompts prompts, AppVersion version)
    : IJobHandler<CollectOrder>
{
    public Task HandleAsync(CollectOrder job, CancellationToken cancellationToken) =>
        job.Verify
            ? payments.CheckAsync(job.OrgId, job.Order, job.Payment, version.Value, cancellationToken)
            : prompts.SendAsync(new(job.OrgId, version.Value), job.Order, job.Payment, cancellationToken);
}
