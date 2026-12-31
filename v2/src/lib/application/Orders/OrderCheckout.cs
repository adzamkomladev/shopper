using System.Text.Json.Nodes;
using Npgsql;
using Shopper.Application.Payments;
using Shopper.Application.Verification;
using Shopper.Contracts;
using Shopper.Domain;
using Shopper.Domain.Customers;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Orders;

public sealed record PayOrder(Guid Key, string? Method, string? Network = null, string? Phone = null, Guid? Replace = null);

public sealed record OrderCheckoutView(Guid Id, string Method, string Status, string? Link, string? Refund);

/// <summary>Paystack hosts card details. A committed request starts a mobile money prompt. The browser never supplies a price or a callback address.</summary>
public sealed class OrderCheckout(CommandRunner commands, Paystack provider, PublicSite site, MomoGateways gateways)
{
    public bool CardAvailable => provider.Ready && site.Storefront is not null;

    public async Task<bool> WalletAvailableAsync(NpgsqlConnection db, Guid org, CancellationToken ct) =>
        site.Storefront is not null && await gateways.AvailableAsync(db, org, ct);

    public async Task StartAsync(CommandContext context, Guid orderId, PayOrder form, CancellationToken ct)
    {
        if (site.Storefront is null || (form.Method == "card" && !CardAvailable) || form.Method is not ("card" or "momo"))
            throw new RuleException("UNAVAILABLE", "This shop cannot take that payment.");
        if (form.Method == "momo" && form.Network is not ("mtn" or "telecel" or "at"))
            throw new RuleException("NETWORK", "Choose the mobile money network.");
        var card = await commands.RunAsync<Card?>(
            "order.payment.start",
            context,
            async scope =>
            {
                var order = await scope.Db.FirstAsync(
                    $"""
                    SELECT o.customer_phone,o.email,o.gross,s.slug,s.momo_provider,k.subaccount_code
                    FROM online_order o JOIN org s ON s.id=o.org_id LEFT JOIN kyb_case k ON k.org_id=o.org_id WHERE o.org_id={scope.OrgId} AND o.id={orderId}
                      AND o.view_token_digest={StorefrontOrders.Digest(
                        form.Key
                    )} AND o.status='placed' AND o.hold_expires_at>now()
                    """,
                    r => new
                    {
                        Phone = r.GetString(0),
                        Email = r.Text(1),
                        Total = r.GetInt64(2),
                        Slug = r.GetString(3),
                        Provider = r.GetString(4),
                        Account = r.Text(5),
                    },
                    ct
                ) ?? throw new RuleException("NOT_FOUND", "There is no unpaid order here.");
                if (form.Method == "momo" && gateways.For(order.Provider) is null)
                    throw new RuleException("UNAVAILABLE", "This shop cannot take mobile money online.");
                var wallet = form.Method == "momo";
                var phone =
                    wallet && !string.IsNullOrWhiteSpace(form.Phone)
                        ? CustomerFields.NormalPhone(form.Phone)
                            ?? throw new RuleException("PHONE", "Enter a Ghana mobile money number.")
                        : order.Phone;
                var network = wallet ? form.Network : null;
                var open = await scope.Db.FirstAsync(
                    $"""
                    SELECT id,method,network,phone,
                      method='card' AND checkout_url IS NULL AND created_at<now()-interval '35 seconds'
                    FROM order_payment
                    WHERE org_id={scope.OrgId} AND order_id={orderId} AND status IN ('pending','otp')
                    """,
                    r => new
                    {
                        Id = r.GetGuid(0),
                        Method = r.GetString(1),
                        Network = r.Text(2),
                        Phone = r.GetString(3),
                        Stranded = r.GetBoolean(4),
                    },
                    ct
                );
                // Only an explicit change of the displayed attempt may open another prompt. A
                // resubmission or an older tab must never replace a newer payment.
                if (open?.Id != form.Replace)
                    return new Outcome<Card?>(null, null);
                if (open is not null)
                {
                    var same = open.Method == form.Method && open.Network == network && open.Phone == phone;
                    // A stop during setup leaves a card payment with no link. The provider call gives up after 30 seconds.
                    if (same && !open.Stranded)
                        throw new RuleException(
                            "PAYMENT_OPEN",
                            "That request is still open. Check the payment or use a different number or method."
                        );
                    await scope.Db.ExecuteAsync(
                        $"""
                        UPDATE order_payment SET status='expired',failure_reason='Replaced by a new attempt',updated_at=now()
                        WHERE org_id={scope.OrgId} AND id={open.Id}
                        """,
                        ct
                    );
                    if (await scope.OwnedAsync(open.Id.ToString(), "order-payment", ct) == "waiting")
                        scope.Stage(new CaseMoved(scope.OrgId, "order-payment", open.Id, open.Id.ToString(), true));
                }
                var id = Guid.CreateVersion7();
                var amount = Money.RoundCash(order.Total, Money.Pesewa);
                await scope.Db.ExecuteAsync(
                    $"""
                    INSERT INTO order_payment (org_id,id,order_id,provider,method,network,phone,amount,provider_reference)
                    VALUES ({scope.OrgId},{id},{orderId},{(wallet ? order.Provider : "paystack")},{form.Method},{network},
                      {phone},{amount},{(form.Method == "card" ? id.ToString() : null)})
                    """,
                    ct
                );
                await scope.ClaimAsync(id.ToString(), "order-payment", ct);
                scope.Stage(new CaseMoved(scope.OrgId, "order-payment", id, id.ToString(), false));
                if (form.Method == "momo")
                    scope.Stage(new OrderCollection(scope.OrgId, orderId, id, false));
                var request =
                    form.Method == "card"
                        ? new Card(id, order.Email ?? $"{order.Phone}@pay.shopper.invalid", amount, order.Slug, order.Account)
                        : null;
                return new Outcome<Card?>(
                    request,
                    new AuditDetails(
                        new JsonObject
                        {
                            ["orderId"] = orderId.ToString(),
                            ["replaced"] = open?.Id.ToString(),
                            ["paymentId"] = id.ToString(),
                            ["amount"] = amount,
                        }
                    )
                );
            },
            ct
        );
        if (card is null)
            return;
        // A slow provider must never block the register behind the shop's write lock.
        var callback = new Uri(site.Storefront!, $"/shop/{card.Slug}/orders/{orderId}");
        string? link = null;
        try
        {
            link = await provider.StartCheckoutAsync(card.Id, card.Email, card.Amount, callback, ct, "card", card.Account);
        }
        finally
        {
            // No checkout link escaped if initialization failed. A fresh payment can be opened.
            await commands.RunAsync(
                "order.payment.checkout",
                context,
                async scope =>
                {
                    var changed = await scope.Db.ExecuteAsync(
                        $"""
                        UPDATE order_payment SET checkout_url={link}, status={(
                            link is null ? "failed" : "pending"
                        )},updated_at=now()
                        WHERE org_id={scope.OrgId} AND id={card.Id} AND status='pending'
                        """,
                        CancellationToken.None
                    );
                    if (changed > 0 && link is null)
                        scope.Stage(new CaseMoved(scope.OrgId, "order-payment", card.Id, card.Id.ToString(), true));
                    return new Outcome<bool>(
                        true,
                        changed == 0
                            ? null
                            : new AuditDetails(
                                new JsonObject { ["paymentId"] = card.Id.ToString(), ["ready"] = link is not null }
                            )
                    );
                },
                CancellationToken.None
            );
        }
    }

    private sealed record Card(Guid Id, string Email, long Amount, string Slug, string? Account);

    /// <summary>Only after the order key has been checked.</summary>
    public static Task<OrderCheckoutView?> ReadAsync(NpgsqlConnection db, Guid org, Guid order, CancellationToken ct) =>
        db.FirstAsync(
            $"""
            SELECT p.id,p.method,p.status,CASE WHEN p.status='pending' THEN p.checkout_url END,
              (SELECT r.status FROM order_refund r JOIN order_payment a ON a.org_id=r.org_id AND a.id=r.order_payment_id
               WHERE a.org_id=p.org_id AND a.order_id=p.order_id
               ORDER BY r.status='processed',r.reason IN ('declined','cancelled','short_pick') DESC,r.created_at DESC LIMIT 1)
            FROM order_payment p WHERE p.org_id={org} AND p.order_id={order} ORDER BY p.created_at DESC,p.id DESC LIMIT 1
            """,
            r => new OrderCheckoutView(r.GetGuid(0), r.GetString(1), r.GetString(2), r.Text(3), r.Text(4)),
            ct
        );
}
