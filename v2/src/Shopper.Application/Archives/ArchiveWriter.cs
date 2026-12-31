using System.Buffers.Text;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Npgsql;
using NSec.Cryptography;
using Shopper.Application.Assets;
using Shopper.Domain;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Archives;

internal sealed class ArchiveWriter(MemoryStream output, IReceiptObjects objects) : IDisposable
{
    private const int Limit = 64 * 1024 * 1024;
    private readonly ZipArchive zip = new(output, ZipArchiveMode.Create, leaveOpen: true);
    public Dictionary<string, ArchiveRows> Tables { get; } = [];

    public ArchivePart Add(string path, byte[] bytes, int? rows = null)
    {
        CheckSize(bytes.Length);
        using var entry = zip.CreateEntry(path, CompressionLevel.NoCompression).Open();
        entry.Write(bytes);
        return new ArchivePart(path, bytes.Length, Convert.ToHexStringLower(SHA256.HashData(bytes)), rows);
    }

    private void CheckSize(long bytes)
    {
        if (bytes > Limit - output.Length)
            throw new RuleException("CONFLICT", "This archive exceeds 64 MiB. Use the transfer service for a larger shop.");
    }

    public async Task FinishAsync(NpgsqlConnection db, CommandContext context, CancellationToken ct)
    {
        var org = context.OrgId;
        var shop = await db.FirstAsync(
            $"SELECT name,slug FROM org WHERE id={org}",
            r => new ArchiveShop(org, r.GetString(0), r.GetString(1)),
            ct
        );
        var signing = await db.FirstAsync(
            $"SELECT private_key,public_key FROM archive_key WHERE org_id={org}",
            r => new { Private = r.GetString(0), Public = r.GetString(1) },
            ct
        );
        if (shop is null || signing is null)
            throw new RuleException("CONFLICT", "Archive signing is unavailable.");
        var blobs = new List<ArchivePart>();
        var registered = await ArchiveInventory.DocumentsAsync(db, org, ct);
        var seen = new HashSet<string>();
        foreach (var file in registered)
        {
            if (file.Path == file.Key && !file.Key.StartsWith("fiscal/", StringComparison.Ordinal))
                throw new RuleException("CONFLICT", "Review the registered fiscal file path.");
            if (file.Key.Contains('\\') || file.Key.Split('/').Any(s => s is "" or "." or "..") || !seen.Add(file.Key))
                throw new RuleException("CONFLICT", "Review duplicate or invalid file names before exporting.");
            CheckSize(file.Length);
            var bytes = await db.FirstAsync(
                $"SELECT content FROM archive_file WHERE org_id={org} AND key={file.Path} AND bytes={file.Length} AND sha256={file.Hash}",
                r => r.GetFieldValue<byte[]>(0),
                ct
            ) ?? await objects.ReadAsync($"{org}/{file.Key}", checked((int)file.Length), ct);
            var part = Add($"blobs/{file.Key}", bytes);
            if (part.Bytes != file.Length || part.Sha256 != file.Hash)
                throw new RuleException("CONFLICT", "A registered document has changed. Restore it and try again.");
            blobs.Add(part);
        }
        var manifest = new ArchiveManifest(
            1,
            context.AppVersion,
            (int)Migrator.LastV1Migrations,
            DateTimeOffset.UtcNow,
            signing.Public,
            shop,
            Tables,
            [.. blobs]
        );
        var json = JsonSerializer.SerializeToUtf8Bytes(manifest, ArchiveJson.Default.ArchiveManifest);
        var secret = JsonNode.Parse(signing.Private)!["d"]!.GetValue<string>();
        using var key = Key.Import(SignatureAlgorithm.Ed25519, Base64Url.DecodeFromChars(secret), KeyBlobFormat.RawPrivateKey);
        if (Base64Url.EncodeToString(key.PublicKey.Export(KeyBlobFormat.RawPublicKey)) != signing.Public)
            throw new RuleException("CONFLICT", "The archive signing key does not match.");
        Add("manifest.json", json);
        Add("manifest.sig", Encoding.UTF8.GetBytes(Base64Url.EncodeToString(SignatureAlgorithm.Ed25519.Sign(key, json))));
    }

    public void Dispose()
    {
        zip.Dispose();
        CheckSize(0);
    }
}
