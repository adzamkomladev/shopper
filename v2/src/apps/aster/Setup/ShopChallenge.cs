using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Shopper.Application.Verification;
using Shopper.Domain;

namespace Shopper.Apps.Aster.Setup;

/// <summary>V1's optional bot check. Only the server can decide whether to spend an SMS or reserve stock.</summary>
internal sealed class ShopChallenge
{
    private static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(5),
    };
    private readonly string? _secret;
    private readonly Uri? _origin;
    private readonly Uri _verify;

    public ShopChallenge(IConfiguration config, PublicSite site)
    {
        _origin = site.Origin;
        _secret = config["SHOPPER_TURNSTILE_SECRET"];
        SiteKey = config["SHOPPER_TURNSTILE_SITE"] is { Length: > 0 } key ? key : null;
        if ((SiteKey is null) != string.IsNullOrEmpty(_secret) || SiteKey is not null && _origin is null)
            throw new InvalidOperationException("Set both Turnstile keys and the public origin, or leave both keys empty.");
        _verify = new Uri(
            PublicServices.Endpoint(config["SHOPPER_TURNSTILE_ADDRESS"] ?? "https://challenges.cloudflare.com/"),
            "turnstile/v0/siteverify"
        );
    }

    public string? SiteKey { get; }

    public async Task RequireAsync(HttpContext http, string action, CancellationToken ct)
    {
        if (SiteKey is null)
            return;
        var token = http.Request.Headers["X-Shopper-Challenge"].ToString();
        if (token.Length is > 0 and <= 2048)
        {
            var form = new JsonObject
            {
                ["secret"] = _secret,
                ["response"] = token,
                ["remoteip"] = http.Connection.RemoteIpAddress?.ToString(),
            };
            try
            {
                using var body = new StringContent(form.ToJsonString(), Encoding.UTF8, "application/json");
                using var reply = await Client.PostAsync(_verify, body, ct);
                if (reply.IsSuccessStatusCode)
                {
                    using var data = JsonDocument.Parse(await reply.Content.ReadAsByteArrayAsync(ct));
                    var answer = data.RootElement;
                    if (
                        answer.ValueKind == JsonValueKind.Object
                        && answer.TryGetProperty("success", out var success)
                        && success.ValueKind == JsonValueKind.True
                        && answer.TryGetProperty("action", out var purpose)
                        && purpose.ToString() == action
                        && answer.TryGetProperty("hostname", out var host)
                        && host.ToString() == _origin!.Host
                    )
                        return;
                }
            }
            catch (Exception e)
                when (e is HttpRequestException or JsonException || e is OperationCanceledException && !ct.IsCancellationRequested
                )
            {
                throw new RuleException("CHECK_UNAVAILABLE", "The verification service could not be reached. Please try again.");
            }
        }
        throw new RuleException("CHECK_REQUIRED", "Complete the verification and try again.");
    }
}
