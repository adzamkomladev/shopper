using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Shopper.Domain;

namespace Shopper.Application.Payments;

/// <param name="Amount">What the provider says it moved, in our units.</param>
public sealed record ProviderEvent(
    string Kind,
    string Reference,
    long? Amount,
    string? Message = null,
    string? RefundId = null,
    string? RefundReference = null,
    string? Currency = null,
    string Provider = "paystack",
    string? TransactionId = null
)
{
    public bool Refund => Kind.StartsWith("refund.", StringComparison.Ordinal);
}

/// <summary>Reads what Paystack sends, once its signature proves who sent it.</summary>
public static class PaystackWebhook
{
    public const string Header = "Paystack-Signature";

    /// <summary>Paystack's older header, sent while the shop keeps a secret key.</summary>
    public const string OlderHeader = "x-paystack-signature";

    private static readonly TimeSpan Tolerance = TimeSpan.FromMinutes(5);

    /// <returns>Null when neither signature proves the body.</returns>
    public static ProviderEvent? Read(
        PaystackSettings settings,
        byte[] body,
        string? signature,
        string? older,
        DateTimeOffset now
    )
    {
        var genuine =
            (settings.WebhookSecret is { } secret && Signed(secret, body, signature, now))
            || (settings.Key is { } key && Matches(key, body, older));
        if (!genuine)
            return null;
        var sent = JsonSerializer.Deserialize(body, PaystackJson.Default.PaystackEvent);
        var data = sent?.Data;
        return new ProviderEvent(
            sent?.Event ?? "",
            data?.TransactionReference ?? data?.Reference ?? "",
            data?.Pesewas is { } pesewas and > 0 and < Money.Max / Money.Pesewa ? pesewas * Money.Pesewa : null,
            data?.GatewayResponse,
            data?.IdText,
            data?.RefundReference,
            data?.Currency
        );
    }

    /// <summary><c>t=1760270400,v1=whk_id:hex</c>, signing the time and the body. An event may carry several signatures.</summary>
    private static bool Signed(string secret, byte[] body, string? header, DateTimeOffset now)
    {
        var parts = (header ?? "")
            .Split(',', StringSplitOptions.TrimEntries)
            .Select(p => p.Split('=', 2))
            .Where(p => p.Length == 2);
        var fields = parts.ToLookup(p => p[0], p => p[1]);
        if (
            fields["t"].ToList() is not [var stamp]
            || !long.TryParse(stamp, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds)
            || Math.Abs(now.ToUnixTimeSeconds() - seconds) > Tolerance.TotalSeconds
        )
            return false;
        byte[] signed = [.. Encoding.UTF8.GetBytes($"{stamp}."), .. body];
        return fields["v1"].Any(v => Matches(secret, signed, v[(v.IndexOf(':') + 1)..]));
    }

    private static bool Matches(string secret, byte[] body, string? hex) =>
        hex is { Length: HMACSHA512.HashSizeInBytes * 2 }
        && hex.All(char.IsAsciiHexDigit)
        && CryptographicOperations.FixedTimeEquals(
            HMACSHA512.HashData(Encoding.UTF8.GetBytes(secret), body),
            Convert.FromHexString(hex)
        );
}
