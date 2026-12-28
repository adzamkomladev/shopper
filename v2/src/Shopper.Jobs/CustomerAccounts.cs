using Runwick;
using Shopper.Application.Customers;
using Shopper.Persistence.Commands;

namespace Shopper.Jobs;

/// <summary>Staged with every entry on a customer's ledgers while the shop charges interest or lets points lapse.</summary>
[JobName("customer.account.wake")]
public sealed record WakeAccountJob(Guid OrgId, Guid CustomerId) : IQueueJob;

internal sealed class WakeAccountHandler(IWorkflowClient workflows, IJobContext job) : IJobHandler<WakeAccountJob>
{
    /// <summary>One workflow per customer: the first entry starts it, every later one only wakes it.</summary>
    public async Task HandleAsync(WakeAccountJob wake, CancellationToken cancellationToken)
    {
        var run = await workflows.StartAsync(
            new CustomerAccount(wake.OrgId, wake.CustomerId),
            new WorkflowStartOptions { BusinessId = wake.CustomerId.ToString() },
            cancellationToken
        );
        await workflows.SignalAsync(run.RunId, CustomerAccount.Wake, true, job.JobId.Value.ToString(), ct: cancellationToken);
    }
}

/// <summary>One customer's account over the years: sleeps to the next date something falls due, posts it, and looks again.</summary>
[WorkflowName("customer.account")]
public sealed record CustomerAccount(Guid OrgId, Guid CustomerId) : IWorkflow<bool>
{
    public const string Wake = "wake";
}

internal sealed class CustomerAccountHandler(AccountUpkeep upkeep, AppVersion version) : IWorkflowHandler<CustomerAccount, bool>
{
    /// <summary>Long waits are cut so the saved history starts afresh before it grows.</summary>
    private const int TurnsPerRun = 50;

    public async Task<bool> RunAsync(CustomerAccount input, IWorkflowContext wf, CancellationToken cancellationToken)
    {
        for (var turn = 0; turn < TurnsPerRun; turn++)
        {
            var due = await wf.StepAsync(
                "next-due",
                () => upkeep.NextDueAsync(input.OrgId, input.CustomerId, cancellationToken),
                turn.ToString()
            );
            var now = await wf.StepAsync("now", () => Task.FromResult(DateTimeOffset.UtcNow), turn.ToString());
            var wait = due - now;
            if (due is null || wait > TimeSpan.Zero)
            {
                await wf.ReadEventAsync<bool>(CustomerAccount.Wake, wait);
                continue;
            }
            var context = new CommandContext(input.OrgId, version.Value);
            await wf.StepAsync(
                "post",
                () => upkeep.PostDueAsync(context, input.CustomerId, now, cancellationToken),
                turn.ToString()
            );
        }
        await wf.ContinueAsNewAsync(input);
        return true;
    }
}
