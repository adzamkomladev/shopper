using Runwick;
using Shopper.Application.Fiscal;
using Shopper.Persistence.Commands;

namespace Shopper.Jobs;

/// <summary>Staged with every VAT invoice and credit note.</summary>
[JobName("fiscal.wake")]
public sealed record WakeFiscalJob(Guid OrgId, Guid StoreId) : IQueueJob;

internal sealed class WakeFiscalHandler(IWorkflowClient workflows, IJobContext job, Sdc sdc) : IJobHandler<WakeFiscalJob>
{
    /// <summary>One workflow per store: the first document starts it, every later one only wakes it.</summary>
    public async Task HandleAsync(WakeFiscalJob wake, CancellationToken cancellationToken)
    {
        // Setting up the SDC restarts the box, which then wakes every store with documents waiting.
        if (!sdc.Ready)
            return;
        var run = await workflows.StartAsync(
            new FiscalStore(wake.OrgId, wake.StoreId),
            new WorkflowStartOptions { BusinessId = $"fiscal-{wake.StoreId}" },
            cancellationToken
        );
        await workflows.SignalAsync(run.RunId, FiscalStore.Wake, true, job.JobId.Value.ToString(), ct: cancellationToken);
    }
}

/// <summary>Sends one store's documents until none wait, then sleeps until the next. A failing one is tried again later.</summary>
[WorkflowName("fiscal.store")]
public sealed record FiscalStore(Guid OrgId, Guid StoreId) : IWorkflow<bool>
{
    public const string Wake = "wake";

    /// <summary>30 seconds, doubling, at most an hour.</summary>
    public static TimeSpan Backoff(int attempts) => TimeSpan.FromSeconds(Math.Min(30 << Math.Clamp(attempts - 1, 0, 7), 3_600));
}

internal sealed class FiscalStoreHandler(FiscalLane lane, AppVersion version) : IWorkflowHandler<FiscalStore, bool>
{
    /// <summary>The saved history starts afresh before it grows.</summary>
    private const int TurnsPerRun = 50;

    public async Task<bool> RunAsync(FiscalStore input, IWorkflowContext wf, CancellationToken cancellationToken)
    {
        var context = new CommandContext(input.OrgId, version.Value);
        var failures = 0;
        for (var turn = 0; turn < TurnsPerRun; turn++)
        {
            // Running this again after a crash is safe: the document's own status says what was sent and what was settled.
            var sent = await wf.TryStepAsync(
                "submit",
                async () =>
                    StepResult<FiscalTurn>.Succeeded(await lane.SubmitNextAsync(context, input.StoreId, cancellationToken)),
                turn.ToString()
            );
            // A database that fails for a while delays the store's documents. Parking the run would strand them for good.
            failures = sent.Succeeded ? 0 : failures + 1;
            var done = sent.Value ?? new FiscalTurn(FiscalTurn.Waiting, failures);
            if (done.State == FiscalTurn.Idle)
                await wf.ReadEventAsync<bool>(FiscalStore.Wake);
            else if (done.State != FiscalTurn.Settled)
                await wf.SleepAsync($"retry-{turn}", FiscalStore.Backoff(done.Attempts));
        }
        await wf.ContinueAsNewAsync(input);
        return true;
    }
}
