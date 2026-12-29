using Runwick;
using Shopper.Application.Payments;
using Shopper.Contracts;
using Shopper.Persistence.Commands;

namespace Shopper.Jobs;

/// <summary>Carries what happened to a payment to the workflow that waits for it, starting that workflow the first time.</summary>
[JobName("payment.momo.moved")]
public sealed record MomoMovedJob(Guid OrgId, string Reference, MomoMessage Message) : IQueueJob;

internal sealed class MomoMovedHandler(IWorkflowClient workflows, IJobContext job) : IJobHandler<MomoMovedJob>
{
    public async Task HandleAsync(MomoMovedJob moved, CancellationToken cancellationToken)
    {
        // The input holds no phone, so any later message finds the same run by the same input.
        var run = await workflows.StartAsync(
            new MomoPayment(moved.OrgId, moved.Reference),
            new WorkflowStartOptions { BusinessId = moved.Reference },
            cancellationToken
        );
        var id = job.JobId.Value.ToString();
        await workflows.SignalAsync(run.RunId, MomoPayment.Moved, moved.Message, id, ct: cancellationToken);
    }
}

/// <summary>Asks the payer, takes their code when the network wants one, and settles the payment within three minutes.</summary>
[WorkflowName("payment.momo")]
public sealed record MomoPayment(Guid OrgId, string Reference) : IWorkflow<string>
{
    public const string Moved = "moved";
}

internal sealed class MomoPaymentHandler(
    IMomoProvider provider,
    MomoGateways gateways,
    MomoUpdates updates,
    AppVersion version,
    MomoTimes times
) : IWorkflowHandler<MomoPayment, string>
{
    public async Task<string> RunAsync(MomoPayment input, IWorkflowContext wf, CancellationToken cancellationToken)
    {
        var (reference, ct) = (input.Reference, cancellationToken);

        Task<string> Perform(string name, string end, Func<Task<MomoOutcome>> ask) => wf.StepAsync(name, async () =>
            {
                var outcome = await ask();
                var at = new Checkpoint(reference, "momo-payment", name, MomoStatus.Settled(outcome.Status) ? "completed" : end);
                var context = new CommandContext(input.OrgId, version.Value);
                var status = await updates.RecordAsync(context, at, outcome, ct);
                // The event can settle a payment while the provider's older answer is on its way here.
                if (MomoStatus.Settled(status) && at.Status != "completed")
                    await updates.RecordAsync(context, at with { Step = "settled", Status = "completed" }, new(status), ct);
                return status;
            });

        // The event already settled the payment; this closes the workflow's own record with it.
        Task<string> Finish() =>
            Perform("settled", "completed", async () =>
                new MomoOutcome((await updates.ReadAsync(input.OrgId, reference, ct)).Status)
            );

        var asked = (await wf.ReadEventAsync<MomoMessage>(MomoPayment.Moved)).Value!;
        var started = await wf.StepAsync("started", () => Task.FromResult(DateTimeOffset.UtcNow));
        var known = await wf.StepAsync("known", () => updates.ReadAsync(input.OrgId, reference, ct));
        if (MomoStatus.Settled(known.Status))
            return await Finish();
        var charge = new MomoCharge(reference, known.Amount, asked.Phone!, known.Network, asked.Email!);
        var status = await Perform("charge", "waiting", async () =>
        {
            // Read before the claim, so a failed read can be retried without losing the prompt.
            charge = charge with { Subaccount = await updates.SubaccountAsync(input.OrgId, reference, ct) };
            // A crash after sending can lose the answer. Follow the normal verification schedule with the same reference.
            if (!await updates.ClaimAsync(new CommandContext(input.OrgId, version.Value), charge, ct))
                return new MomoOutcome(MomoStatus.Pending);
            var current = gateways.For(await updates.ProviderAsync(input.OrgId, reference, ct));
            return current is null ? new MomoOutcome(MomoStatus.Pending) : await current.ChargeAsync(charge, ct);
        });

        var checks = 0;
        for (var turn = 0; !MomoStatus.Settled(status); turn++)
        {
            var last = checks == times.Checks.Count - 1;
            var now = await wf.StepAsync("now", () => Task.FromResult(DateTimeOffset.UtcNow), $"{turn}");
            var wait = started + times.Checks[checks] - now;
            var heard = await wf.ReadEventAsync<MomoMessage>(MomoPayment.Moved, wait > TimeSpan.Zero ? wait : TimeSpan.Zero);
            if (heard is { TimedOut: false, Value: { Kind: MomoMessage.Settled } })
                return await Finish();
            if (heard is { TimedOut: false, Value.Code: { } code })
            {
                if (status == MomoStatus.Code)
                    status = await Perform($"code-{turn}", "waiting", () =>
                        provider.SubmitCodeAsync(reference, known.Amount, code, ct)
                    );
                continue;
            }
            // A box behind a shop's router never hears the provider's event, so it asks, a handful of times.
            var waiting = status;
            status = await Perform($"verify-{checks}", "waiting", () => VerifyAsync(input.OrgId, known, waiting, last, ct));
            checks++;
        }
        if (status == MomoStatus.Expired)
        {
            // Someone may approve on their phone just after the till gave up. Their money must not go unnoticed.
            await wf.SleepAsync("late", times.Late);
            status = await Perform("late-check", "completed", () => VerifyAsync(input.OrgId, known, status, true, ct));
        }
        return status;
    }

    private async Task<MomoOutcome> VerifyAsync(Guid org, MomoView payment, string waiting, bool last, CancellationToken ct)
    {
        try
        {
            var current = gateways.For(await updates.ProviderAsync(org, payment.Reference, ct));
            var found = current is null
                ? new MomoOutcome(MomoStatus.Pending)
                : await current.VerifyAsync(payment.Reference, payment.Amount, ct);
            if (found.Status != MomoStatus.Pending)
                return found;
        }
        catch (Exception lost)
            when (lost is HttpRequestException || (lost is OperationCanceledException && !ct.IsCancellationRequested))
        {
            if (last)
                return new MomoOutcome(MomoStatus.Expired, null, "Nobody could confirm this payment. Check with the payer.");
        }
        return last ? new MomoOutcome(MomoStatus.Expired, null, "The payer did not approve in time.") : new MomoOutcome(waiting);
    }
}

/// <param name="Checks">When a waiting payment is asked about, counted from its start. The last one ends it.</param>
/// <param name="Refund">How long a refund waits to hear before it asks.</param>
public sealed record MomoTimes(IReadOnlyList<TimeSpan> Checks, TimeSpan Late, TimeSpan Refund)
{
    public static readonly MomoTimes Real = new(
        [.. new[] { 15, 30, 60, 120, 180 }.Select(s => TimeSpan.FromSeconds(s))],
        TimeSpan.FromMinutes(10),
        TimeSpan.FromHours(24)
    );
}
