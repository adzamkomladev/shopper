using Runwick;
using Shopper.Application.Reports;
using Shopper.Persistence.Commands;

namespace Shopper.Jobs;

[JobName("day.start")]
public sealed record StartDayJob(Guid OrgId, Guid? StoreId, DateOnly Day) : IQueueJob;

internal sealed class StartDayHandler(IWorkflowClient workflows) : IJobHandler<StartDayJob>
{
    public Task HandleAsync(StartDayJob job, CancellationToken cancellationToken) =>
        job.StoreId is { } store
            ? workflows.StartAsync(
                new StoreDayFlow(job.OrgId, store, job.Day),
                new WorkflowStartOptions { BusinessId = StoreDays.Key(job.OrgId, store, job.Day) },
                cancellationToken
            )
            : workflows.StartAsync(
                new AnchorFlow(job.OrgId, job.Day),
                new WorkflowStartOptions { BusinessId = DailyAnchor.Key(job.OrgId, job.Day) },
                cancellationToken
            );
}

[WorkflowName("store.day")]
public sealed record StoreDayFlow(Guid OrgId, Guid StoreId, DateOnly Day) : IWorkflow<bool>;

internal sealed class StoreDayHandler(StoreDays days, AppVersion version) : IWorkflowHandler<StoreDayFlow, bool>
{
    public async Task<bool> RunAsync(StoreDayFlow input, IWorkflowContext wf, CancellationToken cancellationToken)
    {
        var ctx = new CommandContext(input.OrgId, version.Value);
        var hours = await wf.StepAsync("open", () => days.OpenAsync(ctx, input.StoreId, input.Day, cancellationToken));
        await AtAsync("opened", hours.Opens);
        await AtAsync("reminder", hours.Closes);
        await AtAsync("close", new DateTimeOffset(input.Day.AddDays(1).ToDateTime(new TimeOnly(0, 5), DateTimeKind.Utc)));
        return true;

        async Task AtAsync(string step, DateTimeOffset time)
        {
            await wf.SleepUntilAsync($"until-{step}", time);
            await wf.StepAsync(step, () => days.StepAsync(ctx, input.StoreId, input.Day, step, cancellationToken));
        }
    }
}

[WorkflowName("audit.anchor")]
public sealed record AnchorFlow(Guid OrgId, DateOnly Day) : IWorkflow<bool>;

internal sealed class AnchorHandler(DailyAnchor anchors, AppVersion version) : IWorkflowHandler<AnchorFlow, bool>
{
    public async Task<bool> RunAsync(AnchorFlow input, IWorkflowContext wf, CancellationToken cancellationToken)
    {
        await wf.StepAsync("anchor", () =>
            anchors.RecordAsync(new CommandContext(input.OrgId, version.Value), input.Day, cancellationToken)
        );
        return true;
    }
}
