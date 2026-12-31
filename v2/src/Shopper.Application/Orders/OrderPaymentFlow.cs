using System.Text.Json.Nodes;
using Shopper.Application.Workflows;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Orders;

/// <summary>Keep a pending collection distinct from the stock deadline. Only a provider result can settle it.</summary>
public sealed class OrderPaymentFlow(CommandRunner commands) : CaseFlow(commands, "order-payment")
{
    /// <summary>How long to wait for an answer after each check. The first check is at the stock deadline.</summary>
    public static readonly IReadOnlyList<TimeSpan> Retries =
    [
        TimeSpan.FromSeconds(30),
        TimeSpan.FromMinutes(5),
        TimeSpan.FromMinutes(30),
        TimeSpan.FromHours(4),
        TimeSpan.FromHours(24),
        TimeSpan.FromMinutes(5),
    ];

    protected override Task<string?> KeyAsync(CommandScope scope, Guid id, CancellationToken ct) =>
        scope.Db.FirstAsync(
            $"SELECT id FROM order_payment WHERE org_id={scope.OrgId} AND id={id}",
            r => r.GetGuid(0).ToString(),
            ct
        );

    protected override async Task<CaseWait> AdvanceAsync(CommandScope scope, Guid id, string key, CancellationToken ct)
    {
        var (status, due, provider, order, payable) = await scope.Db.FirstAsync(
            $"""
            SELECT p.status,o.hold_expires_at,p.provider,p.order_id,p.provider_reference IS NOT NULL AND NOT EXISTS(
              SELECT FROM payment_event e WHERE e.org_id=p.org_id AND e.provider=p.provider AND e.key={$"charge.failed:{id}"})
            FROM order_payment p
            JOIN online_order o ON o.org_id=p.org_id AND o.id=p.order_id WHERE p.org_id={scope.OrgId} AND p.id={id}
            """,
            r => (r.GetString(0), r.Time(1), r.GetString(2), r.GetGuid(3), r.GetBoolean(4)),
            ct
        );
        // A replaced attempt can still be paid, unless it was never sent or the provider said it failed.
        if (status is not ("pending" or "otp") && !(status == "expired" && payable))
            return await EndAsync(scope, id, key, status, "order.payment.closed", ct);
        if (due > DateTimeOffset.UtcNow)
            return new CaseWait(due);
        var (checks, last) = await scope.Db.FirstAsync(
            $"""
            SELECT count(*),coalesce(max(created_at),now()) FROM workflow_step
            WHERE org_id={scope.OrgId} AND instance_id={key} AND name LIKE 'verify%'
            """,
            r => ((int)r.GetInt64(0), r.Time(1)),
            ct
        );
        if (checks > 0 && last + Retries[Math.Min(checks, Retries.Count) - 1] is var next && next > DateTimeOffset.UtcNow)
            return new CaseWait(next);
        // Staff take over once the checks run out. A late provider event still wakes and settles the payment.
        var exhausted = checks >= Retries.Count;
        // The first check keeps the name that earlier releases saved.
        var step =
            exhausted ? "unconfirmed"
            : checks == 0 ? "verify"
            : $"verify-{checks + 1}";
        var result = await CommandRunner.StepAsync(
            scope,
            new Checkpoint(key, Kind, step, "waiting"),
            _ =>
            {
                if (!exhausted)
                    scope.Stage(new OrderCollection(scope.OrgId, order, id, true));
                var output = new JsonObject
                {
                    ["reference"] = id.ToString(),
                    ["provider"] = provider,
                    ["status"] = exhausted ? "unconfirmed" : "verification_required",
                };
                return Task.FromResult(
                    new Outcome<JsonObject>(output, new AuditDetails(output) { Entity = "order_payment", EntityId = id })
                );
            },
            ct
        );
        if (result.Audit is { } audit)
            await scope.AuditAsync(exhausted ? "order.payment.unconfirmed" : "order.payment.verify", audit, ct);
        return exhausted ? new CaseWait() : new CaseWait(DateTimeOffset.UtcNow + Retries[checks]);
    }
}
