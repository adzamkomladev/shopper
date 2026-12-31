using System.Net;
using System.Text.Json.Nodes;
using Npgsql;
using Shopper.Application.Payments;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Orders;

/// <summary>A late payment never reopens a released order. Its return is claimed durably before any provider I/O.</summary>
public sealed class OrderRefunds(CommandRunner commands, NpgsqlDataSource source, IMomoProvider provider)
{
    // Shown to staff. The provider's own words can name a customer or an account, so they are never kept.
    private const string Interrupted =
        "The refund request did not complete. Check the Paystack dashboard before refunding again.";
    private const string Unconfirmed =
        "Paystack has not confirmed this refund. Check the Paystack dashboard before refunding again.";
    private const string Unfinished = "Paystack could not complete this refund. Check the Paystack dashboard.";
    private const string Refused = "Paystack refused this refund. Check the Paystack dashboard.";
    private const string Busy = "Paystack is busy. This refund will be sent again shortly.";
    private const string TooBusy = "Paystack was too busy to take this refund. Send it from the Paystack dashboard.";

    /// <summary>Sends a refund nobody has claimed, or asks about one already sent.</summary>
    /// <param name="retry">False on the last try: a provider that is still busy then ends it.</param>
    /// <returns>Pending asks to be sent again and requested to be checked later. Anything else is final.</returns>
    public async Task<string> AdvanceAsync(CommandContext context, Guid id, bool retry, CancellationToken ct)
    {
        var refund = await commands.RunAsync(
            "order.refund.request",
            context,
            async scope =>
            {
                var row = await scope.Db.FirstAsync(
                    $"""
                    UPDATE order_refund r SET updated_at=now(),
                      status=CASE WHEN p.provider='hubtel' THEN 'refund_due' ELSE 'requested' END,
                      failure_reason=CASE WHEN p.provider='hubtel' THEN 'Send this refund from your Hubtel dashboard.' END
                    FROM order_payment p WHERE r.org_id={scope.OrgId} AND r.id={id} AND r.status='pending'
                      AND p.org_id=r.org_id AND p.id=r.order_payment_id
                    RETURNING r.order_payment_id,r.amount,r.status
                    """,
                    r => (Payment: r.GetGuid(0), Amount: r.GetInt64(1), Status: r.GetString(2)),
                    ct
                );
                return new Outcome<(Guid Payment, long Amount, string Status)>(
                    row,
                    row.Payment == Guid.Empty ? null : About(id, row.Status)
                );
            },
            ct
        );
        if (refund.Payment == Guid.Empty)
            return await CheckAsync(context, id, ct);
        if (refund.Status != "requested")
            return refund.Status;
        (string Status, string? Reference, string? Reason) said;
        try
        {
            said = Read(await provider.RefundAsync(refund.Payment.ToString(), refund.Amount, ct));
            if (said is { Status: "requested", Reference: null })
                said.Reason = Interrupted;
        }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.TooManyRequests)
        {
            said = retry ? ("pending", null, Busy) : ("failed", null, TooBusy);
        }
        // A request timeout is a 4xx that says nothing about the money.
        catch (HttpRequestException ex)
            when (ex.StatusCode is >= HttpStatusCode.BadRequest and < HttpStatusCode.InternalServerError
                && ex.StatusCode != HttpStatusCode.RequestTimeout
            )
        {
            said = ("failed", null, Refused);
        }
        catch (Exception ex) when (Lost(ex, ct))
        {
            // A signed provider event can resolve an interrupted request. Never send it again.
            said = ("requested", null, Interrupted);
        }
        await RecordAsync(context, id, said, ct);
        return said.Status;
    }

    private async Task<string> CheckAsync(CommandContext context, Guid id, CancellationToken ct)
    {
        (string Status, string? Reference) refund;
        await using (var db = await source.OpenConnectionAsync(ct))
            refund = await db.FirstAsync(
                $"SELECT status,provider_reference FROM order_refund WHERE org_id={context.OrgId} AND id={id}",
                r => (r.GetString(0), r.Text(1)),
                ct
            );
        if (refund.Status != "requested")
            return refund.Status ?? "missing";
        (string Status, string? Reference, string? Reason) said = ("requested", null, Interrupted);
        if (refund.Reference is not null)
        {
            try
            {
                said = Read(await provider.VerifyRefundAsync(refund.Reference, ct));
            }
            catch (Exception ex) when (Lost(ex, ct))
            {
                said.Status = "requested";
            }
            if (said.Status == "requested")
                said.Reason = Unconfirmed;
        }
        await RecordAsync(context, id, said, ct);
        return said.Status;
    }

    private static bool Lost(Exception ex, CancellationToken ct) =>
        ex is HttpRequestException || (ex is OperationCanceledException && !ct.IsCancellationRequested);

    private static (string Status, string? Reference, string? Reason) Read(MomoRefundOutcome answer) =>
        (
            answer.Status == "pending" ? "requested" : answer.Status,
            answer.ProviderReference is "" ? null : answer.ProviderReference,
            answer.Status == "failed" ? Unfinished : null
        );

    public async Task<bool> ApplyAsync(ProviderEvent sent, string version, CancellationToken ct)
    {
        if (sent.Kind is not ("refund.processed" or "refund.failed") || !Guid.TryParseExact(sent.Reference, "D", out var payment))
            return false;
        var refund = await MatchAsync(payment, sent, ct);
        if (refund.Id == Guid.Empty)
            return false;
        await RecordAsync(
            new CommandContext(refund.Org, version),
            refund.Id,
            sent.Kind == "refund.processed" ? ("processed", sent.RefundId, null) : ("failed", sent.RefundId, Unfinished),
            ct
        );
        return true;
    }

    private async Task<(Guid Org, Guid Id)> MatchAsync(Guid payment, ProviderEvent sent, CancellationToken ct)
    {
        await using var db = await source.OpenConnectionAsync(ct);
        var rows = await db.QueryAsync(
            $"""
            SELECT r.org_id,r.id,r.status,r.provider_reference FROM order_refund r
            JOIN order_payment p ON p.org_id=r.org_id AND p.id=r.order_payment_id
            WHERE r.order_payment_id={payment} AND p.provider='paystack' AND r.amount={sent.Amount} AND {sent.Currency}='GHS'
              AND (r.reason IN ('late_payment','duplicate_payment','declined','cancelled','short_pick')
                OR (r.reason IN ('not_accepted','not_fulfilled','uncollected')
                  AND r.provider_reference IN ({sent.RefundId},{sent.RefundReference})))
            """,
            r => (Org: r.GetGuid(0), Id: r.GetGuid(1), Status: r.GetString(2), Reference: r.Text(3)),
            ct
        );
        // A cancelled half-pick can produce two equal refunds. Include processed rows when checking for a replay.
        var named = rows.Where(r => r.Reference != null && (r.Reference == sent.RefundId || r.Reference == sent.RefundReference))
            .ToList();
        if (named is [var match])
            return match.Status == "processed" ? default : (match.Org, match.Id);
        if (rows is not [var only] || only.Status == "processed")
            return default;
        return only.Reference == null || (only.Status == "failed" && sent.Kind == "refund.processed" && sent.RefundId != null)
            ? (only.Org, only.Id)
            : default;
    }

    /// <summary>Only a success can follow a failure, or settle a refund still waiting to be sent.</summary>
    private Task RecordAsync(
        CommandContext context,
        Guid id,
        (string Status, string? Reference, string? Reason) said,
        CancellationToken ct
    ) =>
        commands.RunAsync(
            "order.refund.result",
            context,
            async scope =>
            {
                var moved = await scope.Db.ExecuteAsync(
                    $"""
                    UPDATE order_refund SET status={said.Status},failure_reason={said.Reason},updated_at=now(),
                      provider_reference=CASE WHEN status='failed' THEN coalesce({said.Reference},provider_reference)
                        ELSE coalesce(provider_reference,{said.Reference}) END
                    WHERE org_id={scope.OrgId} AND id={id}
                      AND (status='requested' OR (status IN ('pending','failed') AND {said.Status}='processed'))
                      AND (status IS DISTINCT FROM {said.Status} OR failure_reason IS DISTINCT FROM {said.Reason}
                        OR (provider_reference IS NULL AND {said.Reference}::text IS NOT NULL))
                    """,
                    ct
                );
                return new Outcome<bool>(true, moved == 0 ? null : About(id, said.Status));
            },
            ct
        );

    private static AuditDetails About(Guid id, string status) =>
        new(new JsonObject { ["refundId"] = id.ToString(), ["status"] = status }) { Entity = "order_refund", EntityId = id };
}
