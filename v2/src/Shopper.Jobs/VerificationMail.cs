using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Npgsql;
using Runwick;
using Shopper.Application.Verification;
using Shopper.Persistence;

namespace Shopper.Jobs;

[JobName("verification.mail")]
public sealed record VerificationMail(Guid OrgId, Guid RequestId) : IQueueJob;

/// <summary>Only ids are queued. A retry regenerates the same link and uses the same provider delivery key.</summary>
internal sealed class VerificationHandler(NpgsqlDataSource source, PublicSite site, PublicMail mail)
    : IJobHandler<VerificationMail>
{
    public async Task HandleAsync(VerificationMail job, CancellationToken cancellationToken)
    {
        await using var db = await source.OpenConnectionAsync(cancellationToken);
        var address = await db.FirstAsync(
            $"""
            SELECT email FROM registration_request WHERE id={job.OrgId} AND completed_at IS NULL AND expires_at>now()
            """,
            r => r.GetString(0),
            cancellationToken
        );
        if (address is null)
            return;
        await db.CloseAsync();
        var href = new Uri(site.Origin!, $"/signup/{job.OrgId}?token={site.Token("registration", job.OrgId)}");
        await mail.SendAsync(
            job.RequestId,
            address,
            "Finish setting up your shop",
            $"Use this private link to create your shop within 24 hours.\n\n{href}\n\nIf you didn’t ask for it, ignore this email.",
            cancellationToken
        );
    }
}

public sealed class PublicMail(PublicSite site) : IDisposable
{
    private readonly HttpClient _client = new() { BaseAddress = site.Mail, Timeout = TimeSpan.FromSeconds(15) };

    public async Task SendAsync(Guid delivery, string to, string subject, string text, CancellationToken ct, byte[]? pdf = null)
    {
        var email = new JsonObject
        {
            ["from"] = site.From,
            ["to"] = new JsonArray(to),
            ["subject"] = subject,
            ["text"] = text,
        };
        if (pdf is not null)
            email["attachments"] = new JsonArray(
                new JsonObject { ["filename"] = "receipt.pdf", ["content"] = Convert.ToBase64String(pdf) }
            );
        using var request = new HttpRequestMessage(HttpMethod.Post, "emails");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", site.Key);
        request.Headers.Add("Idempotency-Key", delivery.ToString());
        request.Content = JsonContent.Create(email, MailJson.Default.JsonObject);
        using var response = await _client.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
    }

    public void Dispose() => _client.Dispose();
}

[JsonSerializable(typeof(JsonObject))]
internal sealed partial class MailJson : JsonSerializerContext;
