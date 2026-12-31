using Runwick;
using Shopper.Application.Workflows;
using Shopper.Domain;
using Shopper.Persistence.Commands;

namespace Shopper.Jobs;

[JobName("case.moved")]
public sealed record CaseMovedJob(Guid OrgId, string Kind, Guid Id, string Key, bool Wake) : IQueueJob;

internal sealed class CaseMovedHandler(IWorkflowClient workflows, IJobContext job) : IJobHandler<CaseMovedJob>
{
    public async Task HandleAsync(CaseMovedJob change, CancellationToken cancellationToken)
    {
        var run = await workflows.StartAsync(
            new CaseWorkflow(change.OrgId, change.Kind, change.Id, change.Key),
            new WorkflowStartOptions { BusinessId = $"{change.Kind}:{change.Key}" },
            cancellationToken
        );
        if (change.Wake)
            await workflows.SignalAsync(run.RunId, CaseWorkflow.Moved, true, job.JobId.Value.ToString(), ct: cancellationToken);
    }
}

[WorkflowName("case.follow")]
public sealed record CaseWorkflow(Guid OrgId, string Kind, Guid Id, string Key) : IWorkflow<bool>
{
    public const string Moved = "moved";
}

internal sealed class CaseWorkflowHandler(IEnumerable<CaseFlow> flows, AppVersion version) : IWorkflowHandler<CaseWorkflow, bool>
{
    public async Task<bool> RunAsync(CaseWorkflow input, IWorkflowContext wf, CancellationToken cancellationToken)
    {
        var flow = flows.Single(f => f.Kind == input.Kind);
        var context = new CommandContext(input.OrgId, version.Value);
        for (var turn = 0; turn < 50; turn++)
        {
            var state = await wf.StepAsync(
                "advance",
                async () =>
                {
                    try
                    {
                        return await flow.NextAsync(context, input.Id, input.Key, cancellationToken);
                    }
                    catch (RuleException transfer) when (transfer.Code == "MOVING")
                    {
                        // A transfer can be cancelled. Pause without exhausting the workflow's failure retries.
                        return new CaseWait(DateTimeOffset.UtcNow.AddDays(1));
                    }
                },
                turn.ToString()
            );
            if (state.Ended)
                return true;
            var now = await wf.StepAsync("now", () => Task.FromResult(DateTimeOffset.UtcNow), turn.ToString());
            if (state.Deadline is null || state.Deadline > now)
                await wf.ReadEventAsync<bool>(CaseWorkflow.Moved, state.Deadline - now);
        }
        await wf.ContinueAsNewAsync(input);
        return true;
    }
}
