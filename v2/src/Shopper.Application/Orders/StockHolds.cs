using Shopper.Domain;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Orders;

/// <param name="Products">How many different products are held.</param>
public sealed record HeldOrder(Guid OrderId, DateTimeOffset ExpiresAt, int Products);

/// <summary>
/// Stock kept for an order, inside whichever command needs it. The command holds the organization's lock, so two orders
/// never both take the last unit.
/// </summary>
public static class StockHolds
{
    public const string Expired = "expired";
    public const string Cancelled = "cancelled";

    /// <summary>
    /// Holds every product on the order at its own branch until the order's hold runs out, or refuses and holds nothing.
    /// A refusal must end the caller's command: it is the rollback that takes back what the command wrote before.
    /// </summary>
    /// <returns>The hold, and whether this call made it. A retry finds the one it already has.</returns>
    public static async Task<(HeldOrder Held, bool Made)> ReserveAsync(CommandScope scope, Guid orderId, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        var order = await FindAsync(scope, orderId, ct);
        var wanted = await WantedAsync(scope, orderId, order.BranchId, now, ct);
        var held = await scope.Db.QueryAsync(
            $"SELECT product_id, quantity_thousandths, released_at IS NOT NULL FROM stock_hold WHERE org_id = {scope.OrgId} AND order_id = {orderId}",
            r => (Product: r.GetGuid(0), Quantity: (long)r.GetInt32(1), Released: r.GetBoolean(2)),
            ct
        );
        if (order.Status != "placed" || order.ExpiresAt <= now || held.Any(h => h.Released))
            throw new RuleException("HOLD_ENDED", "This order no longer keeps its items. Place a new order.");
        if (wanted.Count == 0)
            throw new RuleException("ORDER_EMPTY", "This order has no products to keep.");
        var answer = new HeldOrder(orderId, order.ExpiresAt, wanted.Count);
        if (held.Count > 0)
            return held.Select(h => (h.Product, h.Quantity)).ToHashSet().SetEquals(wanted.Select(w => (w.Product, w.Quantity)))
                ? (answer, false)
                : throw new RuleException("CONFLICT", "This order already keeps different items.");
        var shortOf = wanted.Where(w => w.Available < w.Quantity).Select(w => w.Name).ToList();
        if (shortOf.Count > 0)
            throw new RuleException("STOCK_SHORT", $"Not enough left of: {string.Join(", ", shortOf)}.");

        await scope.Db.ExecuteAsync(
            $"""
            INSERT INTO stock_hold (org_id, branch_id, order_id, product_id, quantity_thousandths, expires_at)
            SELECT {scope.OrgId}, {order.BranchId}, {orderId}, product, quantity, {order.ExpiresAt}
            FROM unnest({wanted.Select(w => w.Product).ToArray()}, {wanted.Select(w =>
                w.Quantity
            ).ToArray()}) AS line(product, quantity)
            """,
            ct
        );
        scope.Stage(new OrderMoved(scope.OrgId, orderId));
        return (answer, true);
    }

    /// <summary>Gives back what an order still holds and wakes its workflow. Releasing twice changes nothing.</summary>
    /// <returns>How many products were given back.</returns>
    public static async Task<int> ReleaseAsync(CommandScope scope, Guid orderId, string reason, CancellationToken ct)
    {
        var released = await scope.Db.ExecuteAsync(
            $"""
            UPDATE stock_hold SET released_at = now(), release_reason = {reason}, updated_at = now()
            WHERE org_id = {scope.OrgId} AND order_id = {orderId} AND released_at IS NULL
            """,
            ct
        );
        // The workflow itself releases an expired hold, so there is nobody to wake.
        if (released > 0 && reason != Expired)
            scope.Stage(new OrderMoved(scope.OrgId, orderId));
        return released;
    }

    /// <summary>The order, if this shop has it and the caller's branch, when it has one, is the order's.</summary>
    internal static async Task<OrderHead> FindAsync(CommandScope scope, Guid orderId, CancellationToken ct) =>
        await scope.Db.FirstAsync(
            $"""
            SELECT status, branch_id, hold_expires_at FROM online_order WHERE org_id = {scope.OrgId} AND id = {orderId}
              AND ({scope.Context.BranchId}::uuid IS NULL OR branch_id = {scope.Context.BranchId}::uuid)
            """,
            r => new OrderHead(r.GetString(0), r.GetGuid(1), r.Time(2)),
            ct
        ) ?? throw new RuleException("NOT_FOUND", "Order not found.");

    /// <summary>
    /// Available is on hand less every hold still running, so a late release never keeps a unit off sale. As in v1, a relay
    /// shop's figure is what its box last published, and orders that box has taken are already in it.
    /// </summary>
    private static Task<List<Wanted>> WantedAsync(
        CommandScope scope,
        Guid orderId,
        Guid branch,
        DateTimeOffset now,
        CancellationToken ct
    ) =>
        scope.Db.QueryAsync(
            $"""
            SELECT p.id, p.name, w.quantity, (
                coalesce((SELECT sum(m.quantity_thousandths) FROM stock_movement m
                  LEFT JOIN online_order o ON o.org_id = m.org_id AND o.id = m.order_id
                  WHERE m.org_id = p.org_id AND m.branch_id = {branch} AND m.product_id = p.id AND o.relay_acked_at IS NULL), 0)
                + coalesce((SELECT a.quantity_thousandths FROM online_availability a
                  WHERE a.org_id = p.org_id AND a.branch_id = {branch} AND a.product_id = p.id), 0)
                - coalesce((SELECT sum(h.quantity_thousandths) FROM stock_hold h
                  WHERE h.org_id = p.org_id AND h.branch_id = {branch} AND h.product_id = p.id
                    AND h.released_at IS NULL AND h.expires_at > {now}), 0)
              )::bigint
            FROM (
              SELECT product_id, sum(quantity_thousandths)::bigint AS quantity FROM online_order_line
              WHERE org_id = {scope.OrgId} AND order_id = {orderId} AND kind = 'product' GROUP BY product_id
            ) w JOIN product p ON p.org_id = {scope.OrgId} AND p.id = w.product_id
            ORDER BY p.name
            """,
            r => new Wanted(r.GetGuid(0), r.GetString(1), r.GetInt64(2), r.GetInt64(3)),
            ct
        );

    internal sealed record OrderHead(string Status, Guid BranchId, DateTimeOffset ExpiresAt);

    private sealed record Wanted(Guid Product, string Name, long Quantity, long Available);
}
