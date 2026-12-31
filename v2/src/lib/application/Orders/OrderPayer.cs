using Shopper.Domain;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Orders;

/// <summary>Money retained for the sale. Late or duplicate payments are already owed back separately.</summary>
internal sealed record OrderPayer(Guid Id, string Method, long Amount, long Owed)
{
    internal static async Task<OrderPayer> FindAsync(CommandScope scope, Guid id, long gross, CancellationToken ct)
    {
        var payments = await scope.Db.QueryAsync(
            $"""
            SELECT p.id,p.method,p.amount,coalesce(r.amount,0)
            FROM order_payment p
            LEFT JOIN order_refund r ON r.org_id=p.org_id AND r.order_payment_id=p.id AND r.reason='short_pick'
            WHERE p.org_id={scope.OrgId} AND p.order_id={id} AND p.status='confirmed'
              AND NOT EXISTS(SELECT FROM order_refund f WHERE f.org_id=p.org_id AND f.order_payment_id=p.id AND f.reason<>'short_pick')
            """,
            r => new OrderPayer(r.GetGuid(0), r.GetString(1), r.GetInt64(2), r.GetInt64(3)),
            ct
        );
        if (payments is not [var payment] || payment.Amount != Money.RoundCash(gross, Money.Pesewa))
            throw new RuleException("CONFLICT", "Check this order in Payments. A single full payment could not be identified.");
        return payment;
    }

    internal async Task<Guid> RefundAsync(CommandScope scope, string reason, long amount, CancellationToken ct)
    {
        if (amount <= 0 || amount % Money.Pesewa != 0 || amount > Money.Subtract(Amount, Owed))
            throw new RuleException("CONFLICT", "Check the payment. The refund must fit the remaining payment in whole pesewas.");
        var refund = Guid.CreateVersion7();
        await scope.Db.ExecuteAsync(
            $"""
            INSERT INTO order_refund(org_id,id,order_payment_id,amount,reason)
            VALUES ({scope.OrgId},{refund},{Id},{amount},{reason})
            """,
            ct
        );
        scope.Stage(new OrderRefundDue(scope.OrgId, refund));
        return refund;
    }
}
