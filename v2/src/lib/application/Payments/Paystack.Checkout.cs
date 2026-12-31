using System.Net.Http.Json;
using Shopper.Domain;

namespace Shopper.Application.Payments;

public sealed partial class Paystack
{
    /// <summary>Paystack hosts the payment details. An authorization URL is never proof of payment.</summary>
    public async Task<string> StartCheckoutAsync(
        Guid id,
        string email,
        long amount,
        Uri callback,
        CancellationToken ct,
        string? method = null,
        string? subaccount = null
    )
    {
        if (!Ready || amount <= 0 || amount % Money.Pesewa != 0)
            throw new RuleException("CHECKOUT_UNAVAILABLE", "Payment isn’t available for this order.");
        var checkout = new PaystackCheckout(
            id.ToString(),
            email,
            amount / Money.Pesewa,
            "GHS",
            callback.ToString(),
            method == null ? ["card", "mobile_money"] : [method == "momo" ? "mobile_money" : "card"],
            subaccount
        );
        using var content = JsonContent.Create(checkout, PaystackJson.Default.PaystackCheckout);
        var (_, data) = await RequireAsync(HttpMethod.Post, "transaction/initialize", content, ct);
        return
            data.Reference == checkout.Reference
            && Uri.TryCreate(data.AuthorizationUrl, UriKind.Absolute, out var url)
            && url.Scheme == "https"
            && url.Host == "checkout.paystack.com"
            && url.UserInfo.Length == 0
            ? url.ToString()
            : throw new RuleException("CHECKOUT_FAILED", "The checkout link could not be verified. Try again.");
    }
}

internal sealed record PaystackCheckout(
    string Reference,
    string Email,
    long Amount,
    string Currency,
    string CallbackUrl,
    string[] Channels,
    [property: System.Text.Json.Serialization.JsonIgnore(
        Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    )]
        string? Subaccount
);
