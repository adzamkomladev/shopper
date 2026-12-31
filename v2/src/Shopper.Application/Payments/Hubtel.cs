using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Shopper.Contracts;
using Shopper.Domain;

namespace Shopper.Application.Payments;

/// <summary>Receive Money is sent once. A prompt reply or unsigned callback can trigger a read of the original transaction.</summary>
public sealed class Hubtel : IMomoCollection, IDisposable
{
    private readonly HttpClient _http = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(30),
        MaxResponseContentBufferSize = 64 * 1024,
    };
    private readonly Uri _receive;
    private readonly Uri _status;
    private readonly Uri _callback;

    public Hubtel(string client, string secret, string merchant, Uri callback, Uri address, Uri status)
    {
        var account = Uri.EscapeDataString(merchant);
        _receive = new Uri(address, $"/merchantaccount/merchants/{account}/receivemoney/mobilemoney");
        _status = new Uri(status, $"/transactions/{account}/status");
        _callback = callback;
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Basic",
            Convert.ToBase64String(Encoding.UTF8.GetBytes($"{client}:{secret}"))
        );
    }

    public async Task<MomoOutcome> ChargeAsync(MomoCharge charge, CancellationToken ct)
    {
        var body = new JsonObject
        {
            ["CustomerName"] = "Shopper customer",
            ["CustomerMsisdn"] = $"233{charge.Phone[^9..]}",
            ["CustomerEmail"] = charge.Email,
            ["Channel"] = charge.Network switch
            {
                "mtn" => "mtn-gh",
                "telecel" => "vodafone-gh",
                _ => "tigo-gh",
            },
            ["Amount"] = JsonNode.Parse(Money.ToInput(charge.Amount)),
            ["PrimaryCallbackUrl"] = _callback.AbsoluteUri,
            ["Description"] = "Shopper sale",
            ["ClientReference"] = charge.Reference,
        };
        using var request = new HttpRequestMessage(HttpMethod.Post, _receive)
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        var (refused, reply) = await SendAsync(request, ct);
        return reply switch
        {
            null => new MomoOutcome(MomoStatus.Pending),
            { ResponseCode: "0001" } when !refused => new MomoOutcome(MomoStatus.Pending, reply.Data?.TransactionId),
            // No code here settles a payment: the payer may have been debited, so only the status lookup decides.
            { ResponseCode: { Length: 4 } code } when code.All(char.IsAsciiDigit) => await VerifyAsync(
                charge.Reference,
                charge.Amount,
                ct
            ),
            _ when refused => await VerifyAsync(charge.Reference, charge.Amount, ct),
            _ => new MomoOutcome(MomoStatus.Pending),
        };
    }

    public async Task<MomoOutcome> VerifyAsync(string reference, long amount, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            new Uri(_status, $"?clientReference={Uri.EscapeDataString(reference)}")
        );
        var (refused, reply) = await SendAsync(request, ct);
        if (!refused && reply is { ResponseCode: "0000", Data: { } data } && data.ClientReference == reference)
        {
            if (data.Status == "Failed")
                return Declined(reference);
            if (
                data.Status == "Paid"
                && data.Amount.ValueKind == JsonValueKind.Number
                && Money.TryParse(data.Amount.GetRawText(), out var paid)
                && paid == amount
            )
                return new MomoOutcome(MomoStatus.Confirmed, data.TransactionId);
        }
        return new MomoOutcome(MomoStatus.Pending);
    }

    public static async Task<string?> ReadCallbackAsync(Stream input, CancellationToken ct)
    {
        try
        {
            var reply = await JsonSerializer.DeserializeAsync(input, HubtelJson.Default.HubtelReply, ct);
            if (
                reply is
                { ResponseCode: not null, Data: { ClientReference: { } reference, Amount.ValueKind: JsonValueKind.Number } }
            )
                return Guid.TryParseExact(reference, "D", out var id) && id.Version == 7 ? id.ToString() : null;
        }
        catch (JsonException)
        {
            // The provider must get a client error for an unreadable callback.
        }
        throw new RuleException("MALFORMED", "Invalid Hubtel callback.");
    }

    /// <returns>Refused is a 4xx. No reply means it was lost, unreadable or a server error, which says nothing.</returns>
    private async Task<(bool Refused, HubtelReply? Reply)> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        try
        {
            using var response = await _http.SendAsync(request, ct);
            var refused = (int)response.StatusCode is >= 400 and < 500;
            if (!refused && !response.IsSuccessStatusCode)
                return default;
            var body = await response.Content.ReadAsByteArrayAsync(ct);
            return (refused, JsonSerializer.Deserialize(body, HubtelJson.Default.HubtelReply));
        }
        catch (Exception ex)
            when (ex is HttpRequestException or JsonException || (ex is OperationCanceledException && !ct.IsCancellationRequested)
            )
        {
            return default;
        }
    }

    private static MomoOutcome Declined(string reference) => new(MomoStatus.Failed, reference, "Hubtel declined the payment.");

    public void Dispose() => _http.Dispose();
}

internal sealed record HubtelReply(string? ResponseCode, HubtelData? Data);

internal sealed record HubtelData(string? ClientReference, string? Status, string? TransactionId, JsonElement Amount);

[JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(HubtelReply))]
internal sealed partial class HubtelJson : JsonSerializerContext;
