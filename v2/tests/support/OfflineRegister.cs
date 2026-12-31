using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Shopper.Contracts;
using Shopper.Domain;

namespace Shopper.Tests.Support;

/// <summary>
/// v1's golden register in the raw JSON it sends, after its server session ran out at 08:00 and it opened an offline one.
/// The golden sales were made at 12:00.
/// </summary>
public sealed class OfflineRegister(Box box)
{
    public static readonly DateTimeOffset Noon = Golden.At;
    private static readonly JsonNode Parent = Golden.Data["session"]!;
    private static readonly string[] Withheld =
    [
        "refund.approve",
        "register.settings",
        "sale.discount",
        "sale.price_override",
        "sale.void",
        "shift.approve",
    ];

    public static readonly string[] Held = [.. Parent["permissions"]!.AsArray().Select(p => p!.GetValue<string>())];
    public static readonly string[] Kept = [.. Held.Except(Withheld)];

    public static async Task<(Database Database, Box Box)> StartAsync()
    {
        var database = await Database.BeforeTradingAsync();
        await database.RunAsync("UPDATE cashier_session SET expires_at = '2026-10-15T08:00:00Z'");
        return (database, await Box.StartAsync(database));
    }

    public static string ProofOf(Guid id) => $"{Golden.Proof}.{id}";

    public static JsonObject Session(
        DateTimeOffset? issuedAt = null,
        TimeSpan? length = null,
        IEnumerable<string>? permissions = null
    )
    {
        var from = issuedAt ?? Noon.AddHours(-1);
        return new JsonObject
        {
            ["parentSessionId"] = Parent["id"]!.DeepClone(),
            ["issuedAt"] = IsoTime.Format(from),
            ["expiresAt"] = IsoTime.Format(from + (length ?? TimeSpan.FromHours(8))),
            ["permissions"] = new JsonArray([.. (permissions ?? Kept).Select(p => JsonValue.Create(p))]),
        };
    }

    /// <returns>"accepted", or the code the sale was refused with.</returns>
    public async Task<string> PushAsync(
        Guid id,
        JsonObject? session = null,
        string? proof = null,
        string sale = "cash with change"
    )
    {
        var sold = Golden.Sales.Single(s => s.Name == sale).Raw["event"]!.DeepClone();
        sold["sale"]!["sessionId"] = id.ToString();
        var body = new JsonObject
        {
            ["requestId"] = Guid.CreateVersion7().ToString(),
            ["protocol"] = Protocol.Version,
            ["receiptLastUsed"] = 0,
            ["events"] = new JsonArray(sold),
            ["proofs"] = new JsonArray(
                new JsonObject
                {
                    ["sessionId"] = id.ToString(),
                    ["proof"] = proof ?? ProofOf(id),
                    ["grant"] = "signed by v1",
                    ["offline"] = session ?? Session(),
                }
            ),
        };
        var answer = await PostAsync("/api/sync/push", body);
        return answer["accepted"]!.AsArray().Count == 1 ? "accepted" : answer["rejected"]![0]!["code"]!.GetValue<string>();
    }

    /// <summary>A typed request as v1 sends it from an offline session. Its own answer does not matter here.</summary>
    public Task<JsonNode> SendAsync(string path, object request)
    {
        var body = JsonSerializer.SerializeToNode(request, request.GetType(), ContractsJson.Default.Options)!.AsObject();
        body["offline"] = Session();
        return PostAsync(path, body, mustSucceed: false);
    }

    public async Task<JsonNode> PostAsync(string path, JsonObject body, bool mustSucceed = true)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, new MediaTypeHeaderValue("application/json")),
        };
        var headers = new Dictionary<string, string>();
        var token = Golden.Data["identity"]!["deviceToken"]!.GetValue<string>();
        new DemoRegister(Shop.Register, token, new ReceiptCodes("", "")).Authorize(headers);
        foreach (var (name, value) in headers)
            request.Headers.Add(name, value);
        using var response = await box.Http.SendAsync(request);
        var said = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode || !mustSucceed, $"{path}: {response.StatusCode} {said} {box.Log}");
        return JsonNode.Parse(said)!;
    }
}
