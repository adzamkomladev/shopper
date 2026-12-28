using System.Text.Json.Nodes;
using Npgsql;
using Shopper.Contracts;
using Shopper.Domain;
using Shopper.Domain.Refunds;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Payments;

public sealed record MomoRefund(Guid Id, string Reference, long Amount, string Status, string? ProviderReference, string? Reason);

/// <summary>Sends refunded MoMo back to the wallets that paid, and records what the provider says became of it.</summary>
public sealed class MomoRefunds(CommandRunner commands, NpgsqlDataSource source)
{
    private const string Pending = "pending";

    /// <summary>
    /// Shares the refund over the sale's confirmed payments in the order they were taken, never more than each still
    /// holds. The provider is asked after the commit, by a workflow.
    /// </summary>
    internal static async Task SendAsync(CommandScope scope, RefundSnapshot refund, CancellationToken ct)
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
        if (paid.Count == 0)
            return;
        var left = Money.RoundCash(refund.Total, Money.Pesewa);
        foreach (var payment in paid)
        {
            var amount = Math.Min(left, payment.Room);
            if (amount <= 0)
                continue;
            left = Money.Subtract(left, amount);
            var id = Guid.CreateVersion7();
            var (status, reason) = payment.Manual ? ("manual", "Refund this payment from the Hubtel dashboard") : (Pending, null);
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

    public async Task<MomoRefund> ReadAsync(Guid orgId, Guid id, CancellationToken ct)
    {
        await using var db = await source.OpenConnectionAsync(ct);
        return await FindAsync(db, orgId, id, ct) ?? throw new RuleException("NOT_FOUND", "Payment refund not found");
    }

    /// <returns>True for the one caller that may ask the provider for this refund.</returns>
    public async Task<bool> ClaimAsync(CommandContext context, Checkpoint at, MomoRefund refund, CancellationToken ct)
    {
        var token = Guid.NewGuid().ToString();
        var saved = await commands.RunStepAsync(
            "payment.refund.sent",
            context,
            at,
            _ =>
            {
                var audit = new JsonObject { ["id"] = refund.Id.ToString(), ["amount"] = refund.Amount };
                return Task.FromResult(new Outcome<JsonObject>(new JsonObject { ["by"] = token }, new AuditDetails(audit)));
            },
            ct
        );
        return saved["by"]!.GetValue<string>() == token;
    }

    public async Task<string> RecordAsync(
        CommandContext context,
        Checkpoint at,
        Guid id,
        (string Status, string? ProviderReference, string? Reason) said,
        CancellationToken ct
    )
    {
        var saved = await commands.RunStepAsync(
            "payment.refund.updated",
            context,
            at,
            async scope =>
            {
                var status = await ChangeAsync(scope, id, said, ct);
                var output = new JsonObject { ["id"] = id.ToString(), ["status"] = status };
                return new Outcome<JsonObject>(output, new AuditDetails(output.DeepClone().AsObject()));
            },
            ct
        );
        return saved["status"]!.GetValue<string>();
    }

    /// <returns>False when the event is about no open refund here.</returns>
    public async Task<bool> ApplyAsync(ProviderEvent sent, string appVersion, CancellationToken ct)
    {
        if (sent.Kind is not ("refund.processed" or "refund.failed"))
            return false;
        await using var db = await source.OpenConnectionAsync(ct);
        var known = await db.QueryAsync(
            $"""
            SELECT r.id, r.org_id, r.provider_reference, r.status IN ('pending', 'failed') FROM payment_refund r
            JOIN payment p ON p.org_id = r.org_id AND p.id = r.payment_id
            WHERE p.reference = {sent.Reference} AND r.amount = {sent.Amount ?? 0} ORDER BY r.id
            """,
            r => (Id: r.GetGuid(0), OrgId: r.GetGuid(1), Provider: r.Text(2), Open: r.GetBoolean(3)),
            ct
        );
        await db.CloseAsync();
        // The refund the provider gave this id. Failing that, the only open one it has given none yet; two alike are left
        // for the workflow, which asks by id.
        var named = known.Where(k => sent.RefundId is not null && k.Provider == sent.RefundId).ToList();
        var candidates = (named.Count > 0 ? named : known.Where(k => sent.RefundId is null || k.Provider is null))
            .Where(k => k.Open)
            .ToList();
        if (candidates is not [var found])
            return false;
        var processed = sent.Kind == "refund.processed";
        return await commands.RunAsync(
            "payment.refund.webhook",
            new CommandContext(found.OrgId, appVersion),
            async scope =>
            {
                if (!await MomoUpdates.FirstTimeAsync(scope, $"{sent.Kind}:{sent.RefundId ?? found.Id.ToString()}", sent, ct))
                    return new Outcome<bool>(true, null);
                var reason = processed ? null : "Paystack could not refund this payment";
                await ChangeAsync(scope, found.Id, (processed ? "processed" : "failed", sent.RefundId, reason), ct);
                scope.Stage(new MomoRefundMoved(scope.OrgId, found.Id, Settled: true));
                var audit = new JsonObject
                {
                    ["id"] = found.Id.ToString(),
                    ["reference"] = sent.Reference,
                    ["kind"] = sent.Kind,
                };
                return new Outcome<bool>(true, new AuditDetails(audit));
            },
            ct
        );
    }

    /// <summary>Only a success can follow a failure. A processed refund, or one done by hand, is final.</summary>
    private static async Task<string> ChangeAsync(
        CommandScope scope,
        Guid id,
        (string Status, string? ProviderReference, string? Reason) said,
        CancellationToken ct
    )
    {
        await scope.Db.ExecuteAsync(
            $"""
            UPDATE payment_refund SET status = {said.Status}, failure_reason = {said.Reason}, updated_at = now(),
              provider_reference = coalesce({said.ProviderReference}, provider_reference)
            WHERE org_id = {scope.OrgId} AND id = {id}
              AND (status = 'pending' OR (status = 'failed' AND {said.Status == "processed"}))
            """,
            ct
        );
        return (await FindAsync(scope.Db, scope.OrgId, id, ct))?.Status
            ?? throw new RuleException("NOT_FOUND", "Payment refund not found");
    }

    private static Task<MomoRefund?> FindAsync(NpgsqlConnection db, Guid orgId, Guid id, CancellationToken ct) =>
        db.FirstAsync(
            $"""
            SELECT r.id, p.reference, r.amount, r.status, r.provider_reference, r.failure_reason FROM payment_refund r
            JOIN payment p ON p.org_id = r.org_id AND p.id = r.payment_id WHERE r.org_id = {orgId} AND r.id = {id}
            """,
            r => new MomoRefund(r.GetGuid(0), r.GetString(1), r.GetInt64(2), r.GetString(3), r.Text(4), r.Text(5)),
            ct
        );
}
