using Runwick;
using Shopper.Application.Access;
using Shopper.Persistence.Commands;

namespace Shopper.Jobs;

[JobName("approval.moved")]
public sealed record ApprovalMovedJob(Guid OrgId, Guid Id, DateTimeOffset ExpiresAt, bool Decided) : IQueueJob;

internal sealed class ApprovalMovedHandler(IWorkflowClient workflows, IJobContext job) : IJobHandler<ApprovalMovedJob>
{
    public async Task HandleAsync(ApprovalMovedJob moved, CancellationToken cancellationToken)
    {
        var run = await workflows.StartAsync(
            new ApprovalFlow(moved.OrgId, moved.Id, moved.ExpiresAt),
            new WorkflowStartOptions { BusinessId = ApprovalRequests.Key(moved.Id) },
            cancellationToken
        );
        if (moved.Decided)
            await workflows.SignalAsync(run.RunId, ApprovalFlow.Decided, true, job.JobId.Value.ToString(), ct: cancellationToken);
    }
}

[WorkflowName("approval")]
public sealed record ApprovalFlow(Guid OrgId, Guid Id, DateTimeOffset ExpiresAt) : IWorkflow<string>
{
    public const string Decided = "manager_approval";
}

internal sealed class ApprovalHandler(ApprovalRequests approvals, AppVersion version) : IWorkflowHandler<ApprovalFlow, string>
{
    public async Task<string> RunAsync(ApprovalFlow input, IWorkflowContext wf, CancellationToken cancellationToken)
    {
        var now = await wf.StepAsync("started", () => Task.FromResult(DateTimeOffset.UtcNow));
        if (input.ExpiresAt > now)
            await wf.ReadEventAsync<bool>(ApprovalFlow.Decided, input.ExpiresAt - now);
        return await wf.StepAsync("closed", () =>
            approvals.CloseAsync(new CommandContext(input.OrgId, version.Value), input.Id, cancellationToken)
        );
    }
}
