using Amazon.S3;
using Amazon.S3.Model;
using Shopper.Application.Assets;
using Shopper.Domain;

namespace Shopper.Apps.Aster.Setup;

/// <summary>R2 and RustFS both accept S3 grants. Only this process holds the bucket credentials.</summary>
internal sealed class ReceiptBucket(IConfiguration settings) : IReceiptObjects, IDisposable
{
    private static readonly HttpClient Reader = new(new HttpClientHandler { AllowAutoRedirect = false });
    private readonly Lazy<AmazonS3Client> _client = new(() =>
        new AmazonS3Client(
            Required(settings, "ACCESS"),
            Required(settings, "SECRET"),
            new AmazonS3Config
            {
                ServiceURL = Required(settings, "ENDPOINT"),
                AuthenticationRegion = settings["SHOPPER_RECEIPTS_REGION"] ?? "auto",
                ForcePathStyle = true,
            }
        )
    );

    public Task<string> SignAsync(string key, DateTimeOffset expires) => LinkAsync(key, expires, HttpVerb.PUT);

    public async Task<byte[]> ReadAsync(string key, int maximum, CancellationToken ct)
    {
        var link = await LinkAsync(key, DateTimeOffset.UtcNow.AddMinutes(1), HttpVerb.GET);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(10));
        using var response = await Reader.GetAsync(link, HttpCompletionOption.ResponseHeadersRead, limit.Token);
        if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > maximum)
            throw new RuleException("CONFLICT", "The receipt is missing or too large.");
        await using var stream = await response.Content.ReadAsStreamAsync(limit.Token);
        var buffer = new byte[maximum + 1];
        var size = await stream.ReadAtLeastAsync(buffer, buffer.Length, false, limit.Token);
        return buffer[..size];
    }

    private Task<string> LinkAsync(string key, DateTimeOffset expires, HttpVerb verb)
    {
        var endpoint = new Uri(Required(settings, "ENDPOINT"));
        if (endpoint.Scheme != "https" && !endpoint.IsLoopback)
            throw new RuleException("STORAGE_OFF", "The private receipts store needs HTTPS.");
        return _client.Value.GetPreSignedURLAsync(
            new GetPreSignedUrlRequest
            {
                BucketName = Required(settings, "BUCKET"),
                Key = key,
                Verb = verb,
                Expires = expires.UtcDateTime,
                Protocol = endpoint.Scheme == "https" ? Protocol.HTTPS : Protocol.HTTP,
                ContentType = verb == HttpVerb.PUT ? "application/pdf" : null,
            }
        );
    }

    private static string Required(IConfiguration settings, string key) =>
        settings[$"SHOPPER_RECEIPTS_{key}"] is { Length: > 0 } value
            ? value
            : throw new RuleException("STORAGE_OFF", "Private receipt storage is not configured.");

    public void Dispose()
    {
        if (_client.IsValueCreated)
            _client.Value.Dispose();
    }
}
