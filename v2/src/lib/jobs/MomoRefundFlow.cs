using System.Net;
using Runwick;
using Shopper.Application.Payments;
using Shopper.Persistence.Commands;

namespace Shopper.Jobs;

/// <summary>Starts a refund's workflow with the refund itself, and tells it when the provider's event settled it.</summary>
[JobName("payment.refund.moved")]
public sealed record MomoRefundMovedJob(Guid OrgId, Guid Id, bool Settled) : IQueueJob;

internal sealed class MomoRefundMovedHandler(IWorkflowClient workflows, IJobContext job) : IJobHandler<MomoRefundMovedJob>
{
    public async Task HandleAsync(MomoRefundMovedJob moved, CancellationToken cancellationToken)
    {
        var run = await workflows.StartAsync(
            new MomoRefundFlow(moved.OrgId, moved.Id),
            new WorkflowStartOptions { BusinessId = moved.Id.ToString() },
            cancellationToken
        );
        if (moved.Settled)
            await workflows.SignalAsync(
                run.RunId,
                MomoRefundFlow.Settled,
                true,
                job.JobId.Value.ToString(),
                ct: cancellationToken
            );
    }
}

/// <summary>Sends one MoMo refund and follows it until the provider says it is done.</summary>
[WorkflowName("payment.refund")]
public sealed record MomoRefundFlow(Guid OrgId, Guid Id) : IWorkflow<string>
{
    public const string Settled = "settled";
}

internal sealed class MomoRefundFlowHandler(IMomoProvider provider, MomoRefunds refunds, AppVersion version, MomoTimes times)
    : IWorkflowHandler<MomoRefundFlow, string>
{
    private const string Type = "momo-refund";
    private const string Pending = "pending";
    private const string Interrupted =
        "The refund request did not complete. Check the Paystack dashboard before refunding again.";
    private const string Unconfirmed =
        "Paystack has not confirmed this refund. Check the Paystack dashboard before refunding again.";

    public async Task<string> RunAsync(MomoRefundFlow input, IWorkflowContext wf, CancellationToken cancellationToken)
    {
        var ct = cancellationToken;
        var status = await wf.StepAsync("refund", () => SendAsync(input, ct));
        if (status != Pending)
            return status;
        var heard = await wf.ReadEventAsync<bool>(MomoRefundFlow.Settled, times.Refund);
        if (heard.TimedOut)
            return await wf.StepAsync("verify", () => VerifyAsync(input, ct));
        return await wf.StepAsync("settled", async () =>
            await KeepAsync(input, "settled", await refunds.ReadAsync(input.OrgId, input.Id, ct), ct)
        );
    }

    private async Task<string> SendAsync(MomoRefundFlow input, CancellationToken ct)
    {
        var refund = await refunds.ReadAsync(input.OrgId, input.Id, ct);
        if (refund.Status != Pending || refund.ProviderReference is not null)
            return await KeepAsync(input, "refund", refund, ct);
        // Claimed before asking. A process that died in between leaves the claim: the money may have moved, so a person
        // checks and nobody asks twice.
        var asking = new Checkpoint(input.Id.ToString(), Type, "ask", "waiting");
        if (!await refunds.ClaimAsync(new CommandContext(input.OrgId, version.Value), asking, refund, ct))
            return await RecordAsync(input, "refund", (Pending, null, Interrupted), ct);
        (string, string?, string?) said;
        try
        {
            var answer = await provider.RefundAsync(refund.Reference, refund.Amount, ct);
            said = (answer.Status, answer.ProviderReference, null);
        }
        catch (HttpRequestException refused)
            when (refused.StatusCode is >= HttpStatusCode.BadRequest and < HttpStatusCode.InternalServerError)
        {
            said = ("failed", null, refused.Message);
        }
        catch (Exception lost)
            when (lost is HttpRequestException || (lost is OperationCanceledException && !ct.IsCancellationRequested))
        {
            said = (Pending, null, Interrupted);
        }
        return await RecordAsync(input, "refund", said, ct);
    }

    private async Task<string> VerifyAsync(MomoRefundFlow input, CancellationToken ct)
    {
        var refund = await refunds.ReadAsync(input.OrgId, input.Id, ct);
        if (refund.Status != Pending || refund.ProviderReference is null)
            return await KeepAsync(input, "verify", refund, ct);
        var found = await provider.VerifyRefundAsync(refund.ProviderReference, ct);
        // Still unconfirmed: the money stays reserved, and a late event can settle it.
        return await RecordAsync(input, "verify", (found.Status, null, found.Status == Pending ? Unconfirmed : null), ct);
    }

    /// <summary>The refund as it already stands: an event settled it, and the workflow's own record follows.</summary>
    private Task<string> KeepAsync(MomoRefundFlow input, string step, MomoRefund refund, CancellationToken ct) =>
        RecordAsync(input, step, (refund.Status, null, refund.Reason), ct);

    private async Task<string> RecordAsync(
        MomoRefundFlow input,
        string step,
        (string Status, string?, string?) said,
        CancellationToken ct
    )
    {
        var context = new CommandContext(input.OrgId, version.Value);
        var at = new Checkpoint(input.Id.ToString(), Type, step, said.Status == Pending ? "waiting" : "completed");
        var status = await refunds.RecordAsync(context, at, input.Id, said, ct);
        // The event can settle a refund while the provider's older answer is on its way here.
        if (status != Pending && said.Status == Pending)
            await refunds.RecordAsync(context, at with { Step = "settled", Status = "completed" }, input.Id, said, ct);
        return status;
    }
}
