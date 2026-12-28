using Shopper.Domain;
using Shopper.Domain.Refunds;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Payments;

/// <summary>Sends refunded MoMo back to the wallets that paid.</summary>
internal static class MomoPayout
{
    /// <summary>
    /// Wallets are paid whole pesewas. Rounding all that has gone back so far, not each refund alone, makes a sale returned
    /// in parts come to what was paid for it.
    /// </summary>
    private static async Task<long> AmountAsync(CommandScope scope, RefundSnapshot refund, CancellationToken ct)
    {
        var before = await scope.Db.FirstAsync(
            $"""
            SELECT coalesce(sum(total), 0)::bigint FROM refund WHERE org_id = {scope.OrgId}
              AND original_sale_id = {refund.OriginalSaleId} AND tender_kind = 'momo' AND id <> {refund.Id}
            """,
            r => r.GetInt64(0),
            ct
        );
        return Money.RoundCash(Money.Add(before, refund.Total), Money.Pesewa) - Money.RoundCash(before, Money.Pesewa);
    }

    /// <summary>
    /// Shares the refund over the sale's confirmed payments in the order they were taken, never more than each still
    /// holds. The provider is asked after the commit, by a workflow.
    /// </summary>
    public static async Task SendAsync(CommandScope scope, RefundSnapshot refund, CancellationToken ct)
    {
        var paid = await scope.Db.QueryAsync(
            $"""
            SELECT p.id, p.provider = 'hubtel', p.amount - coalesce((SELECT sum(r.amount) FROM payment_refund r
              WHERE r.org_id = p.org_id AND r.payment_id = p.id AND r.status <> 'failed'), 0)::bigint
            FROM sale_tender t JOIN payment p ON p.org_id = t.org_id AND p.id = t.payment_id
            WHERE t.org_id = {scope.OrgId} AND t.sale_id = {refund.OriginalSaleId} AND p.status = 'confirmed'
            ORDER BY t.position
            """,
            r => (Id: r.GetGuid(0), Manual: r.GetBoolean(1), Room: r.GetInt64(2)),
            ct
        );
        var left = await AmountAsync(scope, refund, ct);
        foreach (var payment in paid)
        {
            var amount = Math.Min(left, payment.Room);
            if (amount <= 0)
                continue;
            left = Money.Subtract(left, amount);
            var id = Guid.CreateVersion7();
            var (status, reason) = payment.Manual
                ? ("manual", "Refund this payment from the Hubtel dashboard")
                : ("pending", null);
            await scope.Db.ExecuteAsync(
                $"""
                INSERT INTO payment_refund (id, org_id, payment_id, refund_id, amount, status, failure_reason)
                VALUES ({id}, {scope.OrgId}, {payment.Id}, {refund.Id}, {amount}, {status}, {reason})
                """,
                ct
            );
            if (!payment.Manual)
                scope.Stage(new MomoRefundMoved(scope.OrgId, id));
        }
        if (left > 0)
            throw new RuleException(
                "REFUND_EXCEEDS_TENDER",
                "That is more than the sale's MoMo payments still hold. Refund the rest in cash."
            );
    }
}
