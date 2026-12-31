using Runwick;
using Shopper.Application.Orders;

namespace Shopper.Jobs;

[JobName("order.refund")]
public sealed record ReturnOrderPayment(Guid OrgId, Guid Refund) : IQueueJob;

internal sealed class ReturnOrderHandler(IWorkflowClient workflows) : IJobHandler<ReturnOrderPayment>
{
    public Task HandleAsync(ReturnOrderPayment job, CancellationToken cancellationToken) =>
        workflows.StartAsync(
            new OrderRefundFlow(job.OrgId, job.Refund),
            new WorkflowStartOptions { BusinessId = job.Refund.ToString() },
            cancellationToken
        );
}

/// <summary>Sends an order's refund once, then asks about it until the provider settles it.</summary>
[WorkflowName("order.refund.follow")]
public sealed record OrderRefundFlow(Guid OrgId, Guid Id) : IWorkflow<string>;

internal sealed class OrderRefundFlowHandler(OrderRefunds refunds, AppVersion version, MomoTimes times)
    : IWorkflowHandler<OrderRefundFlow, string>
{
    // One a day. After that the reason stays for staff, and a signed event can still settle it.
    private const int Checks = 14;

    public async Task<string> RunAsync(OrderRefundFlow input, IWorkflowContext wf, CancellationToken cancellationToken)
    {
        var (busy, asked) = (0, 0);
        while (true)
        {
            var turn = (busy + asked).ToString();
            var retry = busy < times.Checks.Count;
            var status = await wf.StepAsync(
                "advance",
                () => refunds.AdvanceAsync(new(input.OrgId, version.Value), input.Id, retry, cancellationToken),
                turn
            );
            if (status == "pending" && retry)
                await wf.SleepAsync($"retry-{turn}", times.Checks[busy++]);
            else if (status == "requested" && asked++ < Checks)
                await wf.SleepAsync($"check-{turn}", times.Refund);
            else
                return status;
        }
    }
}
