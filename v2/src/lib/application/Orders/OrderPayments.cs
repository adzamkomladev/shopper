using System.Text.Json.Nodes;
using Npgsql;
using Shopper.Application.Payments;
using Shopper.Application.Verification;
using Shopper.Contracts;
using Shopper.Domain;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Orders;

/// <summary>Webhooks, phone answers and deadline checks all settle the original reference here.</summary>
public sealed class OrderPayments(CommandRunner commands, NpgsqlDataSource source, MomoGateways gateways)
{
    public async Task CheckAsync(Guid org, Guid order, Guid payment, string version, CancellationToken ct)
    {
        var (amount, name) = await PendingAsync(org, order, payment, ct);
        if (amount <= 0 || gateways.For(name) is not { } provider)
            return;
        MomoOutcome answer;
        try
        {
            answer = await provider.VerifyAsync(payment.ToString(), amount, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException || (ex is TaskCanceledException && !ct.IsCancellationRequested))
        {
            return;
        }
        await ResultAsync(new CommandContext(org, version), payment, amount, answer, ct, name);
    }

    internal async Task ResultAsync(
        CommandContext context,
        Guid payment,
        long amount,
        MomoOutcome answer,
        CancellationToken ct,
        string provider = "paystack"
    )
    {
        if (answer.Status == MomoStatus.Code)
        {
            await commands.RunAsync(
                "order.payment.code",
                context,
                async scope =>
                {
                    var changed = await scope.Db.ExecuteAsync(
                        $"""
                        UPDATE order_payment SET status='otp',updated_at=now()
                        WHERE org_id={scope.OrgId} AND id={payment} AND status='pending' AND method='momo'
                        """,
                        ct
                    );
                    return new Outcome<bool>(
                        true,
                        changed == 0 ? null : new AuditDetails(new JsonObject { ["paymentId"] = payment.ToString() })
                    );
                },
                ct
            );
            return;
        }
        var kind = answer.Status switch
        {
            MomoStatus.Confirmed => "charge.success",
            MomoStatus.Failed when answer.ProviderReference == payment.ToString() => "charge.failed",
            _ => null,
        };
        if (kind is not null)
            await ApplyAsync(
                new ProviderEvent(
                    kind,
                    payment.ToString(),
                    amount,
                    Currency: "GHS",
                    Provider: provider,
                    TransactionId: answer.ProviderReference
                ),
                context.AppVersion,
                ct
            );
    }

    private async Task<(long Amount, string Provider)> PendingAsync(Guid org, Guid order, Guid id, CancellationToken ct)
    {
        await using var db = await source.OpenConnectionAsync(ct);
        return await db.FirstAsync(
            $"""
            SELECT amount,provider FROM order_payment WHERE org_id={org} AND order_id={order} AND id={id}
              AND status IN ('pending','otp','expired')
            """,
            r => (r.GetInt64(0), r.GetString(1)),
            ct
        );
    }

    public async Task<bool> ApplyAsync(ProviderEvent sent, string version, CancellationToken ct)
    {
        if (
            sent.Kind is not ("charge.success" or "charge.failed")
            || sent.Currency != "GHS"
            || sent.Amount is not long amount
            || !Guid.TryParseExact(sent.Reference, "D", out var id)
        )
            return false;
        var org = await MatchAsync(id, amount, sent.Provider, ct);
        if (org == Guid.Empty)
            return false;
        return await commands.RunAsync(
            "order.payment.event",
            new CommandContext(org, version),
            async scope =>
            {
                var success = sent.Kind == "charge.success";
                var payment = await scope.Db.FirstAsync(
                    $"""
                    UPDATE order_payment SET updated_at=now(),
                      status=CASE WHEN {success} THEN 'confirmed' WHEN status='expired' THEN status ELSE 'failed' END,
                      confirmed_at=CASE WHEN {success} THEN now() END,
                      provider_reference=coalesce({sent.TransactionId},provider_reference)
                    WHERE org_id={org} AND id={id} AND provider={sent.Provider} AND amount={amount}
                      AND (status IN ('pending','otp','expired') OR ({success} AND status<>'confirmed'))
                    RETURNING order_id,method,phone
                    """,
                    r => (Order: r.GetGuid(0), Method: r.GetString(1), Phone: r.GetString(2)),
                    ct
                );
                if (payment.Order == Guid.Empty)
                    return new Outcome<bool>(true, null);
                await scope.Db.ExecuteAsync(
                    $"""
                    INSERT INTO payment_event (org_id,provider,key,reference,kind)
                    VALUES ({org},{sent.Provider},{$"{sent.Kind}:{id}"},{sent.Reference},{sent.Kind})
                    ON CONFLICT (org_id,provider,key) DO NOTHING
                    """,
                    ct
                );
                if (success)
                    await OrderSettlement.PayAsync(scope, payment.Order, id, payment.Method, payment.Phone, amount, ct);
                if (await scope.OwnedAsync(id.ToString(), "order-payment", ct) == "waiting")
                    scope.Stage(new CaseMoved(org, "order-payment", id, id.ToString(), true));
                return new Outcome<bool>(
                    true,
                    new AuditDetails(
                        new JsonObject
                        {
                            ["paymentId"] = id.ToString(),
                            ["kind"] = sent.Kind,
                            ["amount"] = amount,
                        }
                    )
                );
            },
            ct
        );
    }

    private async Task<Guid> MatchAsync(Guid id, long amount, string provider, CancellationToken ct)
    {
        await using var db = await source.OpenConnectionAsync(ct);
        return await db.FirstAsync(
            $"SELECT org_id FROM order_payment WHERE id={id} AND amount={amount} AND provider={provider}",
            r => r.GetGuid(0),
            ct
        );
    }
}
