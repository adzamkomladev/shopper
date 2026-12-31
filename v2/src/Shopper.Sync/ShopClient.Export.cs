using Shopper.Contracts;

namespace Shopper.Sync;

public sealed partial class ShopClient
{
    public Task<byte[]> DownloadExportAsync(Guid job, string proof, CancellationToken ct = default) =>
        SendAsync(
            new HttpRequestMessage(HttpMethod.Get, $"/api/manage/exports/{job}")
            {
                Headers = { { Protocol.SessionHeader, proof } },
            },
            (content, token) =>
                content.Headers.ContentType?.MediaType == "application/zip"
                && content.Headers.ContentLength is > 0 and <= 64 * 1024 * 1024
                    ? content.ReadAsByteArrayAsync(token)
                    : throw new ServerUnreachable("The shop did not return a valid archive."),
            ct,
            // The first download verifies the shop's remote documents before signing.
            TimeSpan.FromMinutes(2)
        );
}
