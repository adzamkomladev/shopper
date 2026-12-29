using System.Text.Json.Nodes;
using Npgsql;
using Shopper.Domain;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Orders;

/// <summary>An unpaid order's life: it holds its stock, and is cancelled or expires if nobody pays.</summary>
public sealed class OrderHolds(CommandRunner commands, NpgsqlDataSource source)
{
    /// <summary>Holds a placed order's stock and starts its wait. Asking again returns the same hold.</summary>
    public Task<HeldOrder> HoldAsync(CommandContext context, Guid orderId, CancellationToken ct) =>
        commands.RunAsync(
            "order.hold",
            context,
            async scope =>
            {
                var (held, made) = await StockHolds.ReserveAsync(scope, orderId, ct);
                var payload = new JsonObject
                {
                    ["id"] = orderId.ToString(),
                    ["products"] = held.Products,
                    ["holdExpiresAt"] = IsoTime.Format(held.ExpiresAt),
                };
                return new Outcome<HeldOrder>(held, made ? About(orderId, payload) : null);
            },
            ct
        );

    /// <summary>Cancels an order nobody has paid for; its stock goes back at once. A paid one needs a refund instead.</summary>
    public Task CancelAsync(CommandContext context, Guid orderId, CancellationToken ct) =>
        commands.RunAsync(
            "order.cancelled",
            context,
            async scope =>
            {
                var order = await StockHolds.FindAsync(scope, orderId, ct);
                if (order.Status == StockHolds.Cancelled)
                    return new Outcome<bool>(true, null);
                if (order.Status != "placed")
                    throw new RuleException("CONFLICT", "Only an order that is still waiting for payment can be cancelled.");
                var released = await EndAsync(scope, orderId, StockHolds.Cancelled, ct);
                var payload = new JsonObject { ["id"] = orderId.ToString(), ["released"] = released };
                return new Outcome<bool>(true, About(orderId, payload));
            },
            ct
        );

    /// <summary>When the order stops waiting for payment; null once it no longer waits.</summary>
    public async Task<DateTimeOffset?> DueAsync(Guid orgId, Guid orderId, CancellationToken ct)
    {
        await using var db = await source.OpenConnectionAsync(ct);
        return await db.FirstAsync(
            $"SELECT hold_expires_at FROM online_order WHERE org_id = {orgId} AND id = {orderId} AND status = 'placed'",
            r => (DateTimeOffset?)r.Time(0),
            ct
        );
    }

    public Task<string> WaitAsync(CommandContext context, Guid orderId, CancellationToken ct) =>
        StepAsync(context, orderId, true, ct);

    /// <summary>Recheck under the command lock. A payment or a longer hold can beat the timer.</summary>
    public Task<string> ExpireAsync(CommandContext context, Guid orderId, CancellationToken ct) =>
        StepAsync(context, orderId, false, ct);

    private Task<string> StepAsync(CommandContext context, Guid orderId, bool waiting, CancellationToken ct) =>
        commands.RunAsync(
            "order.ended",
            context,
            async scope =>
            {
                var order = await StockHolds.FindAsync(scope, orderId, ct);
                if (!waiting && order.Status == "placed" && order.ExpiresAt > DateTimeOffset.UtcNow)
                    return new Outcome<string>(order.Status, null);
                var step =
                    waiting ? "held"
                    : order.Status is "placed" or StockHolds.Expired ? StockHolds.Expired
                    : "ended";
                var at = new Checkpoint(orderId.ToString(), "online-order", step, waiting ? "waiting" : "completed");
                var result = await CommandRunner.StepAsync(
                    scope,
                    at,
                    async current =>
                    {
                        var output = new JsonObject { ["id"] = orderId.ToString(), ["status"] = order.Status };
                        if (step == StockHolds.Expired && order.Status == "placed")
                        {
                            output["released"] = await EndAsync(current, orderId, StockHolds.Expired, ct);
                            output["status"] = StockHolds.Expired;
                        }
                        return new Outcome<JsonObject>(output, About(orderId, output));
                    },
                    ct
                );
                if (result.Audit is { } audit)
                    await scope.AuditAsync($"order.{step}", audit, ct);
                return new Outcome<string>(result.Output["status"]!.GetValue<string>(), null);
            },
            ct
        );

    /// <summary>The caller has seen the order waiting for payment under the organization's lock, so nothing moved it since.</summary>
    private static async Task<int> EndAsync(CommandScope scope, Guid orderId, string status, CancellationToken ct)
    {
        await scope.Db.ExecuteAsync(
            $"UPDATE online_order SET status = {status}, updated_at = now() WHERE org_id = {scope.OrgId} AND id = {orderId}",
            ct
        );
        await scope.Db.ExecuteAsync(
            $"""
            INSERT INTO online_order_event (org_id, order_id, status, actor_id)
            VALUES ({scope.OrgId}, {orderId}, {status}, {scope.Context.ActorId}) ON CONFLICT DO NOTHING
            """,
            ct
        );
        return await StockHolds.ReleaseAsync(scope, orderId, status, ct);
    }

    private static AuditDetails About(Guid orderId, JsonObject payload) =>
        new(payload) { Entity = "online_order", EntityId = orderId };
}
