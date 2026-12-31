using System.Security.Cryptography;
using Npgsql;
using Shopper.Application.Assets;
using Shopper.Domain;
using Shopper.Persistence;

namespace Shopper.Apps.Aster.Pages;

internal static class ShopPhotos
{
    internal static async Task<IResult> GetAsync(
        string shop,
        Guid id,
        HttpContext http,
        NpgsqlDataSource source,
        IReceiptObjects store,
        CancellationToken ct
    )
    {
        await using var db = await source.OpenConnectionAsync(ct);
        var visit = await ShopVisit.OpenAsync(http, db, shop, null, ct);
        var file = await db.FirstAsync(
            $"""
            SELECT key,content_type,size_bytes,sha256 FROM asset a
            WHERE org_id={visit.OrgId} AND id={id} AND purpose='product_image' AND bucket='receipts'
              AND content_type IN ('image/jpeg','image/webp','image/png') AND size_bytes BETWEEN 1 AND 2097152
              AND EXISTS(SELECT FROM catalogue_public p WHERE p.org_id=a.org_id AND p.image_asset_id=a.id)
            """,
            r => new
            {
                Key = r.GetString(0),
                Type = r.GetString(1),
                Size = r.GetInt32(2),
                Hash = r.GetString(3),
            },
            ct
        );
        await db.CloseAsync();
        if (file is null)
            return Results.NotFound();
        try
        {
            var bytes = await store.ReadAsync($"{visit.OrgId}/{file.Key}", file.Size, ct);
            if (bytes.Length != file.Size || Convert.ToHexStringLower(SHA256.HashData(bytes)) != file.Hash)
                return Results.NotFound();
            http.Response.Headers.XContentTypeOptions = "nosniff";
            return Results.File(bytes, file.Type);
        }
        catch (RuleException error) when (error.Code is "CONFLICT" or "STORAGE_OFF")
        {
            return Results.NotFound();
        }
    }
}
