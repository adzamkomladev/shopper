using Runwick;
using Shopper.Application.Payments;
using Shopper.Persistence.Commands;

namespace Shopper.Jobs;

[JobName("payment.settlement.refresh")]
public sealed record RefreshSettlementJob(Guid OrgId, DateOnly Day, Guid RequestId) : IQueueJob;

internal sealed class RefreshSettlementHandler(IWorkflowClient workflows) : IJobHandler<RefreshSettlementJob>
{
    public Task HandleAsync(RefreshSettlementJob job, CancellationToken cancellationToken) =>
        workflows.StartAsync(
            new SettlementFlow(job.OrgId, job.Day, job.RequestId),
            new WorkflowStartOptions { BusinessId = SettlementFlow.InstanceId(job.OrgId, job.Day, job.RequestId) },
            cancellationToken
        );
}

[WorkflowName("payment.settlement")]
public sealed record SettlementFlow(Guid OrgId, DateOnly Day, Guid RequestId) : IWorkflow<string>
{
    // A deliberate refresh starts a new run. Redelivery of that request always finds the same one.
    public static string InstanceId(Guid org, DateOnly day, Guid request) => $"settlement-{org}-{day:yyyy-MM-dd}-{request}";
}

internal sealed class SettlementFlowHandler(Settlements settlements, AppVersion version)
    : IWorkflowHandler<SettlementFlow, string>
{
    public async Task<string> RunAsync(SettlementFlow input, IWorkflowContext wf, CancellationToken cancellationToken)
    {
        var context = new CommandContext(input.OrgId, version.Value);
        var instance = SettlementFlow.InstanceId(input.OrgId, input.Day, input.RequestId);
        for (var attempt = 1; ; attempt++)
        {
            var number = attempt;
            var status = await wf.StepAsync(
                "fetch",
                () => settlements.AttemptAsync(context, instance, input.Day, number, cancellationToken),
                number.ToString()
            );
            if (status != "waiting")
                return status;
            await wf.SleepAsync($"retry-{number}", TimeSpan.FromSeconds(1 << number));
        }
    }
}
