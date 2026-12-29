using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Stock;

/// <summary>One open alert for a product at a branch. A change of severity makes it eligible for another notification.</summary>
internal static class StockAlerts
{
    public static Task RefreshAsync(CommandScope scope, Guid branch, IEnumerable<Guid> products, CancellationToken ct) =>
        scope.Db.ExecuteAsync(
            $"""
            WITH levels AS (
              SELECT p.id, coalesce(sum(m.quantity_thousandths), 0)::bigint AS on_hand, r.level_thousandths AS threshold
              FROM unnest({products.Distinct().ToArray()}) p(id)
              LEFT JOIN stock_movement m ON m.org_id = {scope.OrgId} AND m.branch_id = {branch} AND m.product_id = p.id
              LEFT JOIN reorder_point r ON r.org_id = {scope.OrgId} AND r.branch_id = {branch} AND r.product_id = p.id
              GROUP BY p.id, r.level_thousandths
            ), conditions AS (
              SELECT *, CASE WHEN on_hand < 0 THEN 'negative' WHEN on_hand <= threshold THEN 'low' END AS kind
              FROM levels
            ), cleared AS (
              UPDATE stock_alert a SET cleared_at = now(), updated_at = now() FROM conditions c
              WHERE a.org_id = {scope.OrgId} AND a.branch_id = {branch} AND a.product_id = c.id
                AND a.cleared_at IS NULL AND c.kind IS NULL
            )
            INSERT INTO stock_alert (org_id, branch_id, product_id, kind, level_thousandths, on_hand_thousandths)
            SELECT {scope.OrgId}, {branch}, id, kind, coalesce(threshold, 0), on_hand FROM conditions WHERE kind IS NOT NULL
            ON CONFLICT (org_id, branch_id, product_id) WHERE cleared_at IS NULL
            DO UPDATE SET kind = excluded.kind, level_thousandths = excluded.level_thousandths,
              on_hand_thousandths = excluded.on_hand_thousandths, sent_at = NULL, updated_at = now()
            WHERE stock_alert.kind <> excluded.kind
            """,
            ct
        );
}
