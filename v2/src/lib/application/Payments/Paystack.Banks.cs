using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Shopper.Contracts;

namespace Shopper.Application.Payments;

public sealed partial class Paystack
{
    private sealed record Bank(string Name, string Code, bool Active = true);

    private sealed record Directory(bool Status, Bank[] Data);

    [JsonSourceGenerationOptions(
        PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true
    )]
    [JsonSerializable(typeof(Directory))]
    private sealed partial class Banks : JsonSerializerContext;

    public async Task<DeskOption[]> SettlementBanksAsync(CancellationToken ct)
    {
        if (!Ready)
            return [];
        using var request = new HttpRequestMessage(HttpMethod.Get, "bank?currency=GHS&perPage=200");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", settings.Key);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            using var response = await _http.SendAsync(request, timeout.Token);
            if (!response.IsSuccessStatusCode)
                return [];
            var list = await response.Content.ReadFromJsonAsync(Banks.Default.Directory, timeout.Token);
            return list is { Status: true }
                ?
                [
                    .. list
                        .Data.Where(b => b is { Active: true, Code.Length: > 0, Name.Length: > 0 })
                        .Select(b => new DeskOption(b.Code, b.Name)),
                ]
                : [];
        }
        catch (Exception error)
            when (error is JsonException or HttpRequestException
                || error is OperationCanceledException && !ct.IsCancellationRequested
            )
        {
            return [];
        }
    }
}
