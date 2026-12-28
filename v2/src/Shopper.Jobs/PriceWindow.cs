using System.Text.Json.Nodes;
using Runwick;
using Shopper.Application.Catalogue;
using Shopper.Persistence.Commands;

namespace Shopper.Jobs;

/// <summary>Staged with a scheduled price. Starting the workflow here means it exists if, and only if, the price committed.</summary>
[JobName("price.window.open")]
public sealed record OpenPriceWindowJob(Guid OrgId, Guid PriceId, DateTimeOffset StartsAt) : IQueueJob;

internal sealed class OpenPriceWindowHandler(IWorkflowClient workflows) : IJobHandler<OpenPriceWindowJob>
{
    /// <summary>The business id is the price: a second delivery finds the run it already started.</summary>
    public Task HandleAsync(OpenPriceWindowJob job, CancellationToken cancellationToken) =>
        workflows.StartAsync(
            new PriceWindow(job.OrgId, job.PriceId, job.StartsAt),
            new WorkflowStartOptions { BusinessId = PriceWindow.InstanceId(job.PriceId) },
            cancellationToken
        );
}

/// <summary>Waits for a scheduled price's moment, then tells the shop's screens. The wait survives a restart of the box.</summary>
[WorkflowName("price.window")]
public sealed record PriceWindow(Guid OrgId, Guid PriceId, DateTimeOffset StartsAt) : IWorkflow<bool>
{
    public static string InstanceId(Guid priceId) => $"price-{priceId}";
}

internal sealed class PriceWindowHandler(CommandRunner commands, Prices prices, AppVersion version)
    : IWorkflowHandler<PriceWindow, bool>
{
    public async Task<bool> RunAsync(PriceWindow input, IWorkflowContext wf, CancellationToken cancellationToken)
    {
        var context = new CommandContext(input.OrgId, version.Value);
        var instance = PriceWindow.InstanceId(input.PriceId);
        Checkpoint At(string step, string status) => new(instance, "price.window", step, status);

        await wf.StepAsync("schedule", () => ScheduleAsync(context, input, At("schedule", "waiting"), cancellationToken));
        await wf.SleepUntilAsync("until-start", input.StartsAt);
        await wf.StepAsync("start", () => prices.BeginAsync(context, input.PriceId, At("start", "completed"), cancellationToken));
        return true;
    }

    /// <summary>Puts the wait on record, so support can see which prices are due without reading the engine's tables.</summary>
    private async Task ScheduleAsync(CommandContext context, PriceWindow input, Checkpoint at, CancellationToken ct) =>
        await commands.RunStepAsync(
            "price.publish",
            context,
            at,
            _ =>
            {
                var output = new JsonObject
                {
                    ["priceId"] = input.PriceId.ToString(),
                    ["phase"] = "schedule",
                    ["startsAt"] = Domain.IsoTime.Format(input.StartsAt),
                };
                var audit = new AuditDetails(output.DeepClone().AsObject()) { Entity = "price", EntityId = input.PriceId };
                return Task.FromResult(new Outcome<JsonObject>(output, audit));
            },
            ct
        );
}

/// <summary>The build that is running, for audit rows.</summary>
public sealed record AppVersion(string Value);
