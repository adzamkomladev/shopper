using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Npgsql;
using Runwick;
using Shopper.Application.Store;
using Shopper.Persistence;

namespace Shopper.Jobs;

[JobName("shop.code")]
public sealed record ShopCode(Guid OrgId, Guid Login, int Send) : IQueueJob;

internal sealed class ShopCodeHandler(NpgsqlDataSource source, ShopLogin login, Sms sms) : IJobHandler<ShopCode>
{
    public async Task HandleAsync(ShopCode job, CancellationToken ct)
    {
        if (!login.Ready)
            throw new InvalidOperationException("Set up phone sign-in to deliver codes.");
        await using var db = await source.OpenConnectionAsync(ct);
        var row = await db.FirstAsync(
            $"""
            SELECT l.phone,o.name FROM shop_login l JOIN org o ON o.id=l.org_id
            WHERE l.org_id={job.OrgId} AND l.id={job.Login} AND l.sends={job.Send}
              AND l.verified_at IS NULL AND l.attempts<5 AND l.expires_at>now()
            """,
            r => new { Phone = r.GetString(0), Shop = r.GetString(1) },
            ct
        );
        if (row is null)
            return;
        await db.CloseAsync();
        var message =
            $"{login.Code(job.Login, job.Send)} is your {row.Shop} sign-in code. It expires in 10 minutes. Never share it.";
        await sms.SendAsync(row.Phone, message, ct);
    }
}

public sealed class Sms(TextService settings) : IDisposable
{
    private readonly HttpClient _client = new() { BaseAddress = settings.Address, Timeout = TimeSpan.FromSeconds(10) };

    public async Task<string?> SendAsync(string phone, string message, CancellationToken ct)
    {
        var data = new JsonObject
        {
            ["sender"] = settings.Sender,
            ["message"] = message,
            ["recipients"] = new JsonArray("233" + phone[1..]),
        };
        using var request = new HttpRequestMessage(HttpMethod.Post, "api/v2/sms/send");
        request.Headers.Add("api-key", settings.Key);
        request.Content = JsonContent.Create(data, MailJson.Default.JsonObject);
        using var response = await _client.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
        var reply = await response.Content.ReadFromJsonAsync(MailJson.Default.JsonObject, ct);
        if (reply?["status"]?.GetValue<string>() != "success")
            throw new HttpRequestException("The text message was not accepted.");
        return
            reply["data"] is JsonArray { Count: > 0 } rows
            && rows[0] is JsonObject first
            && first["id"] is JsonValue value
            && value.TryGetValue<string>(out var id)
            ? id
            : null;
    }

    public void Dispose() => _client.Dispose();
}
