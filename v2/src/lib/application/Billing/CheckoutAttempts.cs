using System.Text.Json.Nodes;
using Shopper.Application.Workflows;
using Shopper.Domain;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Billing;

/// <summary>V1 allows five checkout attempts. Return a durable deadline so Runwick doesn't multiply provider retries.</summary>
internal static class CheckoutAttempts
{
    internal static async Task<CaseWait?> StepAsync(
        CommandScope scope,
        Checkpoint at,
        string command,
        Func<CommandScope, Task<Outcome<JsonObject>>> run,
        CancellationToken ct
    )
    {
        try
        {
            var result = await CommandRunner.StepAsync(scope, at, run, ct);
            if (result.Audit is { } audit)
                await scope.AuditAsync(command, audit, ct);
            return null;
        }
        catch (Exception outage)
            when (outage is HttpRequestException or RuleException { Code: "CHECKOUT_FAILED" }
                || outage is OperationCanceledException && !ct.IsCancellationRequested
            )
        {
            var attempt = await scope.Db.FirstAsync(
                $"""
                SELECT count(*)::int+1 FROM workflow_step WHERE org_id={scope.OrgId}
                  AND instance_id={at.InstanceId} AND name LIKE 'checkout-failure-%'
                """,
                r => r.GetInt32(0),
                ct
            );
            var failed = attempt >= 5;
            var saved = await CommandRunner.StepAsync(
                scope,
                new Checkpoint(at.InstanceId, at.Type, $"checkout-failure-{attempt}", failed ? "failed" : "waiting"),
                _ =>
                {
                    var output = new JsonObject { ["attempt"] = attempt, ["step"] = at.Step };
                    return Task.FromResult(new Outcome<JsonObject>(output, new AuditDetails(output)));
                },
                ct
            );
            if (saved.Audit is { } audit)
                await scope.AuditAsync(failed ? "billing.checkout.failed" : "billing.checkout.retry", audit, ct);
            return failed ? CaseWait.Done : new CaseWait(DateTimeOffset.UtcNow.AddSeconds(1 << (attempt - 1)));
        }
    }
}
