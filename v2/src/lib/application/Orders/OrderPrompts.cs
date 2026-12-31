using System.Text.Json.Nodes;
using Shopper.Application.Payments;
using Shopper.Contracts;
using Shopper.Domain;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Orders;

public sealed record OrderCode(Guid Key, Guid Payment, string? Code);

/// <summary>Reserve each external call before sending. A missing reply waits for verification, never a second debit.</summary>
public sealed class OrderPrompts(CommandRunner commands, IMomoProvider provider, OrderPayments payments, MomoGateways gateways)
{
    public async Task SendAsync(CommandContext context, Guid order, Guid payment, CancellationToken ct)
    {
        var prompt = await commands.RunAsync<Prompt?>(
            "order.payment.prompt",
            context,
            async scope =>
            {
                var charge = await scope.Db.FirstAsync(
                    $"""
                    UPDATE order_payment p SET provider_reference={payment.ToString()},updated_at=now()
                    FROM online_order o LEFT JOIN kyb_case k ON k.org_id=o.org_id
                    WHERE p.org_id={scope.OrgId} AND p.id={payment} AND p.method='momo' AND
                        ((p.provider='paystack' AND {provider.Ready}) OR (p.provider='hubtel' AND {gateways.For("hubtel")
                        is not null}))
                      AND p.status='pending' AND p.provider_reference IS NULL AND o.org_id=p.org_id AND o.id=p.order_id
                      AND o.id={order} AND o.status='placed' AND o.hold_expires_at>now()
                    RETURNING p.amount,p.phone,p.network,o.email,k.subaccount_code,p.provider
                    """,
                    r => new Prompt(
                        r.GetString(5),
                        new MomoCharge(
                            payment.ToString(),
                            r.GetInt64(0),
                            r.GetString(1),
                            r.GetString(2),
                            r.Text(3) ?? $"{r.GetString(1)}@pay.shopper.invalid",
                            r.Text(4)
                        )
                    ),
                    ct
                );
                return new Outcome<Prompt?>(charge, charge is null ? null : About(payment));
            },
            ct
        );
        if (prompt is null)
            return;
        var answer = await gateways.For(prompt.Provider)!.ChargeAsync(prompt.Charge, ct);
        // Refusing the first request means nothing was charged. Refusing a code proves no such thing.
        if (answer is { Status: MomoStatus.Failed, ProviderReference: null })
            answer = answer with { ProviderReference = payment.ToString() };
        await payments.ResultAsync(context, payment, prompt.Charge.Amount, answer, ct, prompt.Provider);
    }

    private sealed record Prompt(string Provider, MomoCharge Charge);

    public async Task SubmitAsync(CommandContext context, Guid order, OrderCode form, CancellationToken ct)
    {
        if (!provider.Ready || form.Code is not { Length: >= 4 and <= 10 } || !form.Code.All(char.IsAsciiDigit))
            throw new RuleException("INVALID_CODE", "Type the code sent to your phone.");
        var amount = await commands.RunAsync(
            "order.payment.submit",
            context,
            async scope =>
            {
                var due = await scope.Db.FirstAsync(
                    $"""
                    UPDATE order_payment p SET status='pending',updated_at=now()
                    FROM online_order o WHERE p.org_id={scope.OrgId} AND p.id={form.Payment}
                      AND p.status='otp' AND p.method='momo' AND p.provider='paystack' AND o.org_id=p.org_id AND o.id=p.order_id
                      AND o.id={order} AND o.view_token_digest={StorefrontOrders.Digest(form.Key)}
                      AND o.status='placed' AND o.hold_expires_at>now()
                    RETURNING p.amount
                    """,
                    r => r.GetInt64(0),
                    ct
                );
                if (due == 0)
                    throw new RuleException("NOT_FOUND", "There is no code to enter here.");
                return new Outcome<long>(due, About(form.Payment));
            },
            ct
        );
        var answer = await provider.SubmitCodeAsync(form.Payment.ToString(), amount, form.Code, ct);
        await payments.ResultAsync(context, form.Payment, amount, answer, ct);
    }

    private static AuditDetails About(Guid payment) => new(new JsonObject { ["paymentId"] = payment.ToString() });
}
