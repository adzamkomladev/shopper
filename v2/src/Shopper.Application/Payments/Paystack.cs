using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Shopper.Contracts;
using Shopper.Domain;

namespace Shopper.Application.Payments;

/// <param name="Key">The shop's own secret key. Null leaves MoMo off.</param>
/// <param name="WebhookSecret">Signs the events Paystack sends. Shops that have none yet are checked against the key.</param>
public sealed record PaystackSettings(string? Key, string? WebhookSecret, Uri Address)
{
    public static readonly Uri Live = new("https://api.paystack.co/");
}

/// <summary>Mobile money through Paystack's Charge API.</summary>
public sealed partial class Paystack(PaystackSettings settings) : IMomoProvider, IDisposable
{
    private const StringComparison IgnoreCase = StringComparison.OrdinalIgnoreCase;
    private readonly HttpClient _http = new() { BaseAddress = settings.Address, Timeout = TimeSpan.FromSeconds(30) };

    public bool Ready => settings.Key is not null;

    public Task<MomoOutcome> ChargeAsync(MomoCharge charge, CancellationToken ct)
    {
        var provider = charge.Network switch
        {
            "mtn" => "mtn",
            "telecel" => "vod",
            _ => "atl",
        };
        var momo = new PaystackMomo(charge.Phone, provider);
        var body = new PaystackCharge(
            charge.Email,
            charge.Amount / Money.Pesewa,
            "GHS",
            charge.Reference,
            momo,
            charge.Subaccount
        );
        return AttemptAsync(
            "charge",
            body,
            PaystackJson.Default.PaystackCharge,
            d => d.Pays(charge.Reference, charge.Amount),
            ct
        );
    }

    public Task<MomoOutcome> SubmitCodeAsync(string reference, long amount, string code, CancellationToken ct) =>
        AttemptAsync(
            "charge/submit_otp",
            new PaystackCode(reference, code),
            PaystackJson.Default.PaystackCode,
            d => d.Pays(reference, amount),
            ct
        );

    public async Task<MomoOutcome> VerifyAsync(string reference, long amount, CancellationToken ct)
    {
        var (_, data) = await RequireAsync(HttpMethod.Get, $"transaction/verify/{Uri.EscapeDataString(reference)}", null, ct);
        var status = data.Status switch
        {
            "success" when data.Pays(reference, amount) => MomoStatus.Confirmed,
            "failed" or "reversed" => MomoStatus.Failed,
            // Abandoned, ongoing, queued and processing are not settled yet.
            _ => MomoStatus.Pending,
        };
        return new MomoOutcome(status, data.Reference, data.GatewayResponse);
    }

    public Task<MomoRefundOutcome> RefundAsync(string reference, long amount, CancellationToken ct) =>
        RefundAsync(
            HttpMethod.Post,
            "refund",
            JsonContent.Create(new PaystackRefund(reference, amount / Money.Pesewa), PaystackJson.Default.PaystackRefund),
            ct
        );

    public Task<MomoRefundOutcome> VerifyRefundAsync(string providerReference, CancellationToken ct) =>
        RefundAsync(HttpMethod.Get, $"refund/{Uri.EscapeDataString(providerReference)}", null, ct);

    private async Task<MomoRefundOutcome> RefundAsync(HttpMethod method, string path, HttpContent? body, CancellationToken ct)
    {
        var (_, data) = await RequireAsync(method, path, body, ct);
        return new MomoRefundOutcome(data.Status is "processed" or "failed" ? data.Status : "pending", data.IdText ?? "");
    }

    private async Task<MomoOutcome> AttemptAsync<T>(
        string path,
        T body,
        JsonTypeInfo<T> type,
        Func<PaystackData, bool> pays,
        CancellationToken ct
    )
    {
        HttpStatusCode status;
        PaystackAnswer? answer;
        try
        {
            (status, answer) = await SendAsync(HttpMethod.Post, path, JsonContent.Create(body, type), ct);
        }
        catch (Exception lost)
            when (lost is HttpRequestException || (lost is OperationCanceledException && !ct.IsCancellationRequested))
        {
            return new MomoOutcome(MomoStatus.Pending);
        }
        // A wrong code leaves the charge waiting for another try.
        if (answer?.Code == "invalid_otp")
            return new MomoOutcome(MomoStatus.Code, null, answer.Message);
        var data = answer?.Data;
        var message = data?.Message ?? data?.DisplayText;
        return data?.Status switch
        {
            "send_otp" => new MomoOutcome(MomoStatus.Code, data.Reference, message),
            "success" when pays(data) => new MomoOutcome(MomoStatus.Confirmed, data.Reference, message),
            "failed" => new MomoOutcome(MomoStatus.Failed, data.Reference, message),
            // A success that does not say what for included: verifying settles it.
            not null => new MomoOutcome(MomoStatus.Pending, data.Reference, message),
            // Refused outright. Anything else, an earlier try of this same charge included, may have reached the payer.
            null when (int)status is >= 400 and < 500 && answer?.Message is { } why && !why.Contains("duplicate", IgnoreCase) =>
                new MomoOutcome(MomoStatus.Failed, null, why),
            _ => new MomoOutcome(MomoStatus.Pending),
        };
    }

    private async Task<(HttpStatusCode, PaystackData)> RequireAsync(
        HttpMethod method,
        string path,
        HttpContent? body,
        CancellationToken ct
    )
    {
        var (status, answer) = await SendAsync(method, path, body, ct);
        return (int)status < 300 && answer?.Data is { } data
            ? (status, data)
            : throw new HttpRequestException(answer?.Message ?? "Unexpected answer from Paystack", null, status);
    }

    private async Task<(HttpStatusCode, PaystackAnswer?)> SendAsync(
        HttpMethod method,
        string path,
        HttpContent? body,
        CancellationToken ct
    )
    {
        using var request = new HttpRequestMessage(method, path) { Content = body };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", settings.Key);
        using var response = await _http.SendAsync(request, ct);
        try
        {
            return (response.StatusCode, await response.Content.ReadFromJsonAsync(PaystackJson.Default.PaystackAnswer, ct));
        }
        catch (JsonException)
        {
            return (response.StatusCode, null);
        }
    }

    public void Dispose() => _http.Dispose();
}
