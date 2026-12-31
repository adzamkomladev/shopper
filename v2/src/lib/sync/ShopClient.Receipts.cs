using System.Net.Http.Headers;
using Shopper.Contracts;

namespace Shopper.Sync;

public sealed partial class ShopClient
{
    // Never send the device credential or its pinned-server trust settings to an object store.
    private static readonly HttpClient Objects = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = RequestTimeout,
    };

    public Task<ReceiptGrant> ReceiptGrantAsync(ReceiptFile file, CancellationToken ct) =>
        PostAsync("/api/sync/receipts", file, ContractsJson.Default.ReceiptFile, ContractsJson.Default.ReceiptGrant, ct);

    public Task<ReceiptLink> ConfirmReceiptAsync(Guid assetId, CancellationToken ct) =>
        SendAsync(
            new HttpRequestMessage(HttpMethod.Post, $"/api/sync/receipts/{assetId}/confirm"),
            ContractsJson.Default.ReceiptLink,
            ct
        );

    public async Task<Guid> StoreReceiptAsync(ReceiptFile file, byte[] bytes, CancellationToken ct)
    {
        var grant = await ReceiptGrantAsync(file, ct);
        if (grant.Linked)
            return grant.AssetId;
        using var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
        using var response = await Objects.PutAsync(grant.Url, content, ct);
        response.EnsureSuccessStatusCode();
        return (await ConfirmReceiptAsync(grant.AssetId, ct)).AssetId;
    }
}
