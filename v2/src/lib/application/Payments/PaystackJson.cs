using System.Text.Json;
using System.Text.Json.Serialization;
using Shopper.Domain;

namespace Shopper.Application.Payments;

internal sealed record PaystackMomo(string Phone, string Provider);

internal sealed record PaystackCharge(
    string Email,
    long Amount,
    string Currency,
    string Reference,
    PaystackMomo MobileMoney,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Subaccount
);

internal sealed record PaystackCode(string Reference, string Otp);

internal sealed record PaystackRefund(string Transaction, long Amount);

/// <summary>Every answer's envelope. A declined charge is an error status that still carries <c>data.status</c>.</summary>
internal sealed record PaystackAnswer(string? Message = null, string? Code = null, PaystackData? Data = null);

internal sealed record PaystackData(
    string? Status = null,
    string? Reference = null,
    string? Message = null,
    string? DisplayText = null,
    string? GatewayResponse = null,
    JsonElement? Id = null,
    JsonElement? Amount = null,
    string? TransactionReference = null,
    string? RefundReference = null,
    string? AuthorizationUrl = null,
    string? Currency = null
)
{
    public string? IdText => Id is { ValueKind: JsonValueKind.Number or JsonValueKind.String } id ? id.ToString() : null;

    /// <summary>A success is only ours when it is for this payment, in full and in cedis.</summary>
    public bool Pays(string reference, long amount) =>
        (Reference, Currency, Pesewas) == (reference, "GHS", amount / Money.Pesewa);

    /// <summary>In pesewas. Some refund events send it as text.</summary>
    public long? Pesewas => long.TryParse(Amount?.ToString(), out var pesewas) ? pesewas : null;
}

internal sealed record PaystackEvent(string Event, PaystackData? Data = null);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower)]
[JsonSerializable(typeof(PaystackCharge))]
[JsonSerializable(typeof(PaystackCheckout))]
[JsonSerializable(typeof(PaystackCode))]
[JsonSerializable(typeof(PaystackRefund))]
[JsonSerializable(typeof(PaystackAnswer))]
[JsonSerializable(typeof(PaystackEvent))]
internal sealed partial class PaystackJson : JsonSerializerContext;
