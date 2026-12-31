using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Shopper.Domain;

namespace Shopper.Application.Payments;

public sealed partial class Paystack
{
    private sealed record Page<T>(bool Status, List<T> Data, Meta Meta);

    private sealed record Meta(int Page, [property: JsonPropertyName("pageCount")] int Pages);

    private sealed record Settlement(
        JsonElement Id,
        string Status,
        string Currency,
        string SettlementDate,
        long TotalAmount,
        long TotalFees = 0
    );

    private sealed record Transaction(string Reference, string Status, long Amount, long Fees = 0);

    [JsonSourceGenerationOptions(
        PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true
    )]
    [JsonSerializable(typeof(Page<Settlement>), TypeInfoPropertyName = "Payouts")]
    [JsonSerializable(typeof(Page<Transaction>), TypeInfoPropertyName = "Transactions")]
    private sealed partial class Lists : JsonSerializerContext;

    public async Task<List<Payout>> SettlementsAsync(DateOnly day, CancellationToken ct)
    {
        var path = $"settlement?status=success&from={day:yyyy-MM-dd}&to={day:yyyy-MM-dd}&";
        var payouts = new List<Payout>();
        foreach (var item in await PagesAsync(path, Lists.Default.Payouts, ct))
        {
            if (item.Status != "success" || item.Currency != "GHS")
                continue;
            if (
                item.Id.ValueKind is not (JsonValueKind.Number or JsonValueKind.String)
                || string.IsNullOrWhiteSpace(item.Id.ToString())
                || item.TotalAmount < 0
                || item.TotalFees < 0
                || item.SettlementDate.Length < 10
                || !DateOnly.TryParseExact(item.SettlementDate[..10], "yyyy-MM-dd", out var settled)
                || settled != day
            )
                throw new JsonException("Invalid payout identity or date.");
            var id = item.Id.ToString();
            var transactions = await PagesAsync(
                $"settlement/{Uri.EscapeDataString(id)}/transactions?",
                Lists.Default.Transactions,
                ct
            );
            payouts.Add(new Payout(id, settled, [.. transactions.Where(t => t.Status == "success").Select(Line)]));
        }
        return payouts;
    }

    private static PayoutLine Line(Transaction line)
    {
        if (
            string.IsNullOrWhiteSpace(line.Reference)
            || line.Amount < 0
            || line.Fees < 0
            || line.Amount > Money.Max / Money.Pesewa
            || line.Fees > Money.Max / Money.Pesewa
        )
            throw new JsonException("Invalid payout transaction.");
        return new PayoutLine(
            line.Reference,
            Money.MulRatio(line.Amount, Money.Pesewa, 1),
            Money.MulRatio(line.Fees, Money.Pesewa, 1)
        );
    }

    private async Task<List<T>> PagesAsync<T>(string prefix, JsonTypeInfo<Page<T>> type, CancellationToken ct)
    {
        var rows = new List<T>();
        for (var number = 1; ; number++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"{prefix}perPage=100&page={number}");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", settings.Key);
            using var response = await _http.SendAsync(request, ct);
            response.EnsureSuccessStatusCode();
            var result = await response.Content.ReadFromJsonAsync(type, ct);
            if (result is not { Status: true } || result.Meta.Page != number || result.Data.Any(row => row is null))
                throw new JsonException("Invalid settlement page.");
            rows.AddRange(result.Data);
            if (number >= result.Meta.Pages)
                return rows;
        }
    }
}
