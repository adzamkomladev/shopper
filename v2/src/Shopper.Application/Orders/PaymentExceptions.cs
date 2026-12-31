using System.Text.Json.Nodes;
using Npgsql;
using Shopper.Application.Access;
using Shopper.Domain;
using Shopper.Domain.Access;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Orders;

/// <param name="Kind">"refund" for money owed back, "charge" for a payment the provider never answered for.</param>
/// <param name="Reference">What the provider knows the payment by.</param>
public sealed record PaymentException(
    Guid Id,
    string Kind,
    string Status,
    string Provider,
    string Method,
    long Order,
    Guid Reference,
    string? RefundId,
    DateTimeOffset At,
    string Branch,
    long Amount,
    bool CanRecord,
    string? Reason,
    string? ProviderPayment
);

/// <summary>Online payments staff may have to settle by hand. Says nothing about the customer or what the provider wrote.</summary>
public static class PaymentExceptions
{
    public const int Size = 50;

    /// <summary>One row more than a page holds, when there is a next page.</summary>
    public static Task<List<PaymentException>> ReadAsync(
        NpgsqlConnection db,
        Guid org,
        Guid[] branches,
        int page,
        CancellationToken ct,
        int size = Size,
        string? target = null,
        string pattern = "%"
    ) =>
        db.QueryAsync(
            $"""
            SELECT x.id,x.kind,x.status,x.provider,x.method,o.inbox_cursor,x.payment,x.refund,x.at,b.name,x.amount,x.can_record,x.reason,x.provider_payment
            FROM (
              SELECT r.id,'refund' AS kind,r.status,p.provider,p.method,p.order_id,p.id AS payment,r.provider_reference AS refund,
                r.created_at AS at,r.amount,CASE r.status WHEN 'requested' THEN 1 WHEN 'pending' THEN 2 ELSE 0 END AS rank,
                r.status='refund_due' AND p.provider='hubtel' AND p.status='confirmed'
                  AS can_record,r.reason,p.provider_reference AS provider_payment
              FROM order_refund r JOIN order_payment p ON p.org_id=r.org_id AND p.id=r.order_payment_id
              WHERE r.org_id={org} AND r.status IN ('pending','requested','failed','refund_due')
              UNION ALL
              SELECT p.id,'charge',p.status,p.provider,p.method,p.order_id,p.id,NULL,p.created_at,p.amount,3,false,NULL,p.provider_reference
              FROM order_payment p JOIN online_order o ON o.org_id=p.org_id AND o.id=p.order_id
              WHERE p.org_id={org} AND p.status IN ('pending','otp','expired') AND o.hold_expires_at<=now()
                AND NOT EXISTS (SELECT FROM payment_event e WHERE e.org_id=p.org_id AND e.provider=p.provider
                  AND e.reference=p.id::text AND e.kind IN ('charge.success','charge.failed'))
            ) x
            JOIN online_order o ON o.org_id={org} AND o.id=x.order_id
            JOIN branch b ON b.org_id=o.org_id AND b.id=o.branch_id
            WHERE (cardinality({branches})=0 OR o.branch_id=ANY({branches}))
              AND ({target}::text IS NULL OR x.id::text={target})
              AND concat_ws(' ',o.inbox_cursor,x.id,x.payment,x.provider_payment,x.refund,x.status,x.provider,b.name,replace(x.reason,'_',' ')) ILIKE {pattern}
            ORDER BY x.rank,x.at DESC,x.id LIMIT {size + 1} OFFSET {(page - 1L) * size}
            """,
            r => new PaymentException(
                r.GetGuid(0),
                r.GetString(1),
                r.GetString(2),
                r.GetString(3),
                r.GetString(4),
                r.GetInt64(5),
                r.GetGuid(6),
                r.Text(7),
                r.Time(8),
                r.GetString(9),
                r.GetInt64(10),
                r.GetBoolean(11),
                r.Text(12),
                r.Text(13)
            ),
            ct
        );

    /// <summary>A staff attestation for a transfer already completed in Hubtel. Never initiates a refund.</summary>
    public static Task RecordAsync(
        CommandRunner commands,
        CommandContext context,
        Guid id,
        string? receipt,
        CancellationToken ct
    ) =>
        commands.RunAsync(
            "order.refund.record",
            context,
            async scope => new Outcome<bool>(true, await AttestAsync(scope, id, receipt, ct)),
            ct
        );

    internal static async Task<AuditDetails> AttestAsync(CommandScope scope, Guid id, string? receipt, CancellationToken ct)
    {
        var reference = receipt?.Trim();
        if (string.IsNullOrEmpty(reference) || reference.Length > 100 || reference.Any(char.IsWhiteSpace))
            throw new RuleException("REFERENCE", "Enter the refund reference from Hubtel without spaces.");
        var refund = await scope.Db.FirstAsync(
            $"""
            SELECT o.branch_id,r.amount,
              EXISTS (SELECT FROM order_refund prior
                JOIN order_payment paid ON paid.org_id=prior.org_id AND paid.id=prior.order_payment_id
                WHERE prior.org_id=r.org_id AND paid.provider=p.provider
                  AND prior.id<>r.id AND prior.provider_reference={reference})
            FROM order_refund r
            JOIN order_payment p ON p.org_id=r.org_id AND p.id=r.order_payment_id
            JOIN online_order o ON o.org_id=r.org_id AND o.id=p.order_id
            WHERE r.org_id={scope.OrgId} AND r.id={id} AND r.status='refund_due'
              AND p.provider='hubtel' AND p.status='confirmed'
            FOR UPDATE OF r
            """,
            r => (Branch: r.GetGuid(0), Amount: r.GetInt64(1), Used: r.GetBoolean(2)),
            ct
        );
        if (
            refund.Branch == Guid.Empty
            || scope.Context.ActorId is not { } actor
            || !await Grants.HoldsAsync(
                scope.Db,
                scope.OrgId,
                actor,
                Permissions.Reconcile,
                refund.Branch,
                DateTimeOffset.UtcNow,
                ct
            )
        )
            throw new RuleException("NOT_FOUND", "This refund is no longer available. Refresh the list.");
        if (refund.Used)
            throw new RuleException("REFERENCE", "That Hubtel reference already covers another refund.");
        await scope.Db.ExecuteAsync(
            $"""
            UPDATE order_refund SET status='processed',provider_reference={reference},failure_reason=NULL,updated_at=now()
            WHERE org_id={scope.OrgId} AND id={id}
            """,
            ct
        );
        var details = new JsonObject
        {
            ["provider"] = "hubtel",
            ["amount"] = refund.Amount,
            ["branchId"] = refund.Branch.ToString(),
        };
        return new AuditDetails(details) { Entity = "order_refund", EntityId = id };
    }
}
