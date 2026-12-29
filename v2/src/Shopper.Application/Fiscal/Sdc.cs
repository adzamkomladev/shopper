using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Shopper.Application.Fiscal;

/// <summary>The revenue authority's sales data controller. Without both, documents are kept and nothing is sent.</summary>
public sealed record SdcSettings(Uri? Address, string? Key);

/// <param name="Status">Accepted, rejected, or unknown: the SDC may or may not have signed it.</param>
public sealed record SdcAnswer(string Status, SdcSignature? Signature = null, string? Code = null, string? Message = null)
{
    public const string Accepted = "accepted";
    public const string Rejected = "rejected";
    public const string Unknown = "unknown";
}

public sealed record SdcSignature(string SdcId, long Counter, string Signature, string Qr, DateTimeOffset SignedAt);

/// <summary>
/// The E-VAT SDC over HTTP, by the contract v1 was built against. An invoice number is signed once: sending it again
/// returns the first answer, which is how an unknown one is settled.
/// </summary>
public sealed class Sdc(SdcSettings settings) : IDisposable
{
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(15) };

    public bool Ready => settings is { Address: not null, Key: not null };

    public async Task<SdcAnswer> SubmitAsync(string invoiceNumber, JsonNode payload, CancellationToken ct)
    {
        var body = new JsonObject { ["invoiceNumber"] = invoiceNumber, ["payload"] = payload };
        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            $"{settings.Address!.ToString().TrimEnd('/')}/api/v1/invoices"
        )
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        request.Headers.Add("x-api-key", settings.Key);
        try
        {
            using var response = await _http.SendAsync(request, ct);
            return Read(response.StatusCode, await response.Content.ReadAsByteArrayAsync(ct));
        }
        catch (Exception lost)
            when (lost is HttpRequestException || (lost is OperationCanceledException && !ct.IsCancellationRequested))
        {
            return new SdcAnswer(SdcAnswer.Unknown, Message: "The SDC could not be reached");
        }
    }

    /// <summary>Only a complete signature or a complete refusal settles anything.</summary>
    private static SdcAnswer Read(HttpStatusCode status, byte[] body)
    {
        var said = status is HttpStatusCode.OK or HttpStatusCode.UnprocessableEntity ? Parse(body) : null;
        return (status, said) switch
        {
            (
                HttpStatusCode.OK,
                {
                    Status: SdcAnswer.Accepted,
                    SdcId.Length: > 0,
                    Counter: > 0,
                    Signature.Length: > 0,
                    Qr.Length: > 0,
                    SignedAt: { } at
                }
            ) => new SdcAnswer(
                SdcAnswer.Accepted,
                new SdcSignature(said.SdcId, said.Counter.Value, said.Signature, said.Qr, at.ToUniversalTime())
            ),
            (HttpStatusCode.UnprocessableEntity, { Status: SdcAnswer.Rejected, Code.Length: > 0, Message: not null }) =>
                new SdcAnswer(SdcAnswer.Rejected, Code: said.Code, Message: said.Message),
            _ => new SdcAnswer(SdcAnswer.Unknown, Message: $"The SDC replied {(int)status}"),
        };
    }

    private static SdcReply? Parse(byte[] body)
    {
        try
        {
            return JsonSerializer.Deserialize(body, SdcJson.Default.SdcReply);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public void Dispose() => _http.Dispose();
}

internal sealed record SdcReply(
    string? Status = null,
    string? SdcId = null,
    long? Counter = null,
    string? Signature = null,
    string? Qr = null,
    DateTimeOffset? SignedAt = null,
    string? Code = null,
    string? Message = null
);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(SdcReply))]
internal sealed partial class SdcJson : JsonSerializerContext;
