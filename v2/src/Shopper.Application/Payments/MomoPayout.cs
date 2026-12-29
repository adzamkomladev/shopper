using Shopper.Domain;
using Shopper.Domain.Refunds;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Payments;

/// <summary>Sends refunded MoMo back to the wallets that paid.</summary>
internal static class MomoPayout
{
    /// <summary>
    /// Wallets are paid whole pesewas. All that should have gone back by now, rounded once, less what was sent before: a sale
    /// returned in parts then comes to what was paid for it, also after v1, which rounded each refund alone.
    /// </summary>
    private static async Task<long> AmountAsync(CommandScope scope, RefundSnapshot refund, CancellationToken ct)
    {
        var before = await scope.Db.FirstAsync(
            $"""
            SELECT coalesce(sum(r.total), 0)::bigint, coalesce(sum((SELECT sum(p.amount) FROM payment_refund p
              WHERE p.org_id = r.org_id AND p.refund_id = r.id)), 0)::bigint
            FROM refund r WHERE r.org_id = {scope.OrgId} AND r.original_sale_id = {refund.OriginalSaleId}
              AND r.tender_kind = 'momo' AND r.id <> {refund.Id}
            """,
            r => (Total: r.GetInt64(0), Sent: r.GetInt64(1)),
            ct
        );
        return Math.Max(0, Money.RoundCash(Money.Add(before.Total, refund.Total), Money.Pesewa) - before.Sent);
    }

    /// <summary>
    /// Shares the refund over the sale's confirmed payments in the order they were taken, never more than each still
    /// holds. The provider is asked after the commit, by a workflow.
    /// </summary>
    /// <param name="restored">
    /// The box may have taken this refund before, and lost it in a restore or its reply on the way. Check the provider before paying the wallet.
    /// </param>
    public static async Task SendAsync(CommandScope scope, RefundSnapshot refund, bool restored, CancellationToken ct)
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
            var (status, reason) =
                restored ? ("manual", "This refund may already have been sent. Check the payment provider first.")
                : payment.Manual ? ("manual", "Refund this payment from the Hubtel dashboard")
                : ("pending", null);
            await scope.Db.ExecuteAsync(
                $"""
                INSERT INTO payment_refund (id, org_id, payment_id, refund_id, amount, status, failure_reason)
                VALUES ({id}, {scope.OrgId}, {payment.Id}, {refund.Id}, {amount}, {status}, {reason})
                """,
                ct
            );
            if (status == "pending")
                scope.Stage(new MomoRefundMoved(scope.OrgId, id));
        }
        if (left > 0)
            throw new RuleException(
                "REFUND_EXCEEDS_TENDER",
                "That is more than the sale's MoMo payments still hold. Refund the rest in cash."
            );
    }
}
