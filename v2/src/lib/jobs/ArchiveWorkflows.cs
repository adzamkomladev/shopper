using Runwick;
using Shopper.Application.Archives;
using Shopper.Persistence.Commands;

namespace Shopper.Jobs;

[JobName("archive.export")]
public sealed record StartExportJob(Guid OrgId, Guid JobId) : IQueueJob;

[JobName("archive.import")]
public sealed record CheckImportJob(Guid OrgId, Guid ImportId, Guid RequestId) : IQueueJob;

[JobName("archive.fiscal")]
public sealed record ArchiveHourJob(Guid OrgId, Guid StoreId, DateTimeOffset Hour) : IQueueJob;

internal sealed class StartExportHandler(IWorkflowClient workflows) : IJobHandler<StartExportJob>
{
    public Task HandleAsync(StartExportJob job, CancellationToken cancellationToken) =>
        workflows.StartAsync(
            new ExportFlow(job.OrgId, job.JobId),
            new WorkflowStartOptions { BusinessId = ArchiveExports.Key(job.OrgId, job.JobId) },
            cancellationToken
        );
}

internal sealed class CheckImportHandler(IWorkflowClient workflows) : IJobHandler<CheckImportJob>
{
    public Task HandleAsync(CheckImportJob job, CancellationToken cancellationToken) =>
        workflows.StartAsync(
            new PreflightFlow(job.OrgId, job.ImportId, job.RequestId),
            new WorkflowStartOptions { BusinessId = ImportPreflight.Key(job.ImportId, job.RequestId) },
            cancellationToken
        );
}

internal sealed class ArchiveHourHandler(IWorkflowClient workflows) : IJobHandler<ArchiveHourJob>
{
    public Task HandleAsync(ArchiveHourJob job, CancellationToken cancellationToken) =>
        workflows.StartAsync(
            new ArchiveHour(job.OrgId, job.StoreId, job.Hour),
            new WorkflowStartOptions { BusinessId = FiscalArchives.Key(job.OrgId, job.StoreId, job.Hour) },
            cancellationToken
        );
}

[WorkflowName("archive.inventory")]
public sealed record ExportFlow(Guid OrgId, Guid JobId) : IWorkflow<string>;

internal sealed class ExportFlowHandler(ArchiveExports exports, AppVersion version) : IWorkflowHandler<ExportFlow, string>
{
    public async Task<string> RunAsync(ExportFlow input, IWorkflowContext wf, CancellationToken cancellationToken)
    {
        var ctx = new CommandContext(input.OrgId, version.Value);
        for (var attempt = 1; ; attempt++)
        {
            var number = attempt;
            var state = await wf.StepAsync(
                "inventory",
                () => exports.AttemptAsync(ctx, input.JobId, number, cancellationToken),
                number.ToString()
            );
            if (state != "waiting")
                return state;
            await wf.SleepAsync($"retry-{number}", TimeSpan.FromSeconds(1 << number));
        }
    }
}

[WorkflowName("archive.preflight")]
public sealed record PreflightFlow(Guid OrgId, Guid ImportId, Guid RequestId) : IWorkflow<string>;

internal sealed class PreflightHandler(ImportPreflight imports, AppVersion version) : IWorkflowHandler<PreflightFlow, string>
{
    public Task<string> RunAsync(PreflightFlow input, IWorkflowContext wf, CancellationToken cancellationToken) =>
        wf.StepAsync("preflight", async () =>
        {
            var result = await imports.CheckAsync(
                new CommandContext(input.OrgId, version.Value),
                input.ImportId,
                input.RequestId,
                cancellationToken
            );
            return result["status"]!.ToString();
        });
}

[WorkflowName("fiscal.archive")]
public sealed record ArchiveHour(Guid OrgId, Guid StoreId, DateTimeOffset Hour) : IWorkflow<bool>;

internal sealed class FiscalArchiveHandler(FiscalArchives archives, AppVersion version) : IWorkflowHandler<ArchiveHour, bool>
{
    public async Task<bool> RunAsync(ArchiveHour input, IWorkflowContext wf, CancellationToken cancellationToken)
    {
        await wf.SleepUntilAsync("hour-end", input.Hour.AddHours(1));
        await wf.StepAsync("archive", () =>
            archives.ArchiveAsync(new CommandContext(input.OrgId, version.Value), input.StoreId, input.Hour, cancellationToken)
        );
        return true;
    }
}
