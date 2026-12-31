using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Shopper.Contracts;

namespace Shopper.Sync;

public sealed partial class ShopClient
{
    public async Task<Guid> UploadKybAsync(byte[] pdf, string proof, CancellationToken ct = default)
    {
        if (pdf.Length > KybUpload.Limit || !pdf.AsSpan().StartsWith("%PDF-"u8))
            throw new ServerRefused(400, "MALFORMED", "Choose a PDF up to 5 MiB.");
        var file = new KybUpload(pdf.Length, Convert.ToHexStringLower(SHA256.HashData(pdf)));
        var grant = await SignedAsync(
            HttpMethod.Post,
            "/api/manage/kyb/upload",
            proof,
            JsonContent.Create(file, ContractsJson.Default.KybUpload),
            ContractsJson.Default.KybGrant,
            ct
        );
        using var content = new ByteArrayContent(pdf);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
        try
        {
            using var response = await Objects.PutAsync(grant.Url, content, ct);
            response.EnsureSuccessStatusCode();
            return grant.Id;
        }
        catch (OperationCanceledException late) when (!ct.IsCancellationRequested)
        {
            throw new ServerUnreachable("Document storage took too long to answer. Try the upload again.", late, sent: false);
        }
    }
}
