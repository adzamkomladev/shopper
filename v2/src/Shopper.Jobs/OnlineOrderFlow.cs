using Runwick;
using Shopper.Application.Orders;
using Shopper.Persistence.Commands;

namespace Shopper.Jobs;

/// <summary>Staged when an order takes stock and again when it gives it back before time.</summary>
[JobName("order.moved")]
public sealed record OrderMovedJob(Guid OrgId, Guid OrderId) : IQueueJob;

internal sealed class OrderMovedHandler(IWorkflowClient workflows, IJobContext job) : IJobHandler<OrderMovedJob>
{
    /// <summary>One workflow per order: the hold starts it, anything later only wakes it.</summary>
    public async Task HandleAsync(OrderMovedJob moved, CancellationToken cancellationToken)
    {
        var run = await workflows.StartAsync(
            new OnlineOrder(moved.OrgId, moved.OrderId),
            new WorkflowStartOptions { BusinessId = moved.OrderId.ToString() },
            cancellationToken
        );
        await workflows.SignalAsync(run.RunId, OnlineOrder.Moved, true, job.JobId.Value.ToString(), ct: cancellationToken);
    }
}

/// <summary>Waits for an order to be paid or cancelled, and gives its stock back when the hold runs out first.</summary>
[WorkflowName("order.online")]
public sealed record OnlineOrder(Guid OrgId, Guid OrderId) : IWorkflow<string>
{
    public const string Moved = "moved";
}

internal sealed class OnlineOrderHandler(OrderHolds orders, AppVersion version) : IWorkflowHandler<OnlineOrder, string>
{
    public async Task<string> RunAsync(OnlineOrder input, IWorkflowContext wf, CancellationToken cancellationToken)
    {
        var context = new CommandContext(input.OrgId, version.Value);
        await wf.StepAsync("held", () => orders.WaitAsync(context, input.OrderId, cancellationToken));
        for (var turn = 0; ; turn++)
        {
            var due = await wf.StepAsync(
                "due",
                () => orders.DueAsync(input.OrgId, input.OrderId, cancellationToken),
                turn.ToString()
            );
            var now = await wf.StepAsync("now", () => Task.FromResult(DateTimeOffset.UtcNow), turn.ToString());
            if (due is null || due <= now)
            {
                var status = await wf.StepAsync(
                    "finish",
                    () => orders.ExpireAsync(context, input.OrderId, cancellationToken),
                    turn.ToString()
                );
                if (status != "placed")
                    return status;
                continue;
            }
            await wf.ReadEventAsync<bool>(OnlineOrder.Moved, due - now);
        }
    }
}
