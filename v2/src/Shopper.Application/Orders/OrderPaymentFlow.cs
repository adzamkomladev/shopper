using System.Text.Json.Nodes;
using Shopper.Application.Workflows;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Orders;

/// <summary>Keep a pending collection distinct from the stock deadline. Only a provider result can settle it.</summary>
public sealed class OrderPaymentFlow(CommandRunner commands) : CaseFlow(commands, "order-payment")
{
    protected override Task<string?> KeyAsync(CommandScope scope, Guid id, CancellationToken ct) =>
        scope.Db.FirstAsync(
            $"SELECT id FROM order_payment WHERE org_id={scope.OrgId} AND id={id}",
            r => r.GetGuid(0).ToString(),
            ct
        );

    protected override async Task<CaseWait> AdvanceAsync(CommandScope scope, Guid id, string key, CancellationToken ct)
    {
        var payment = await scope.Db.FirstAsync(
            $"""
            SELECT p.status,o.hold_expires_at,p.provider FROM order_payment p
            JOIN online_order o ON o.org_id=p.org_id AND o.id=p.order_id WHERE p.org_id={scope.OrgId} AND p.id={id}
            """,
            r => (Status: r.GetString(0), Due: r.Time(1), Provider: r.GetString(2)),
            ct
        );
        if (payment.Status is not ("pending" or "otp"))
            return await EndAsync(scope, id, key, payment.Status, "order.payment.closed", ct);
        if (payment.Due > DateTimeOffset.UtcNow)
            return new CaseWait(payment.Due);
        var result = await CommandRunner.StepAsync(
            scope,
            new Checkpoint(key, Kind, "verify", "waiting"),
            _ =>
            {
                var output = new JsonObject
                {
                    ["reference"] = id.ToString(),
                    ["provider"] = payment.Provider,
                    ["status"] = "verification_required",
                };
                return Task.FromResult(
                    new Outcome<JsonObject>(output, new AuditDetails(output) { Entity = "order_payment", EntityId = id })
                );
            },
            ct
        );
        if (result.Audit is { } audit)
            await scope.AuditAsync("order.payment.verify", audit, ct);
        return new CaseWait();
    }
}
