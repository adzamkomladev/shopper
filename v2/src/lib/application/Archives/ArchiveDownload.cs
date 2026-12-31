using System.Buffers.Text;
using System.Text.Json.Nodes;
using Npgsql;
using NSec.Cryptography;
using Shopper.Application.Assets;
using Shopper.Domain;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Archives;

/// <summary>Sign one consistent snapshot per job. Concurrent downloads return the first committed copy.</summary>
public sealed class ArchiveDownload(CommandRunner commands, NpgsqlDataSource source, IReceiptObjects objects)
{
    public async Task<byte[]> ReadAsync(CommandContext context, Guid job, CancellationToken ct)
    {
        var existing = await AccessAsync(context, job, null, ct);
        if (existing is not null)
            return existing;
        using var output = new MemoryStream();
        using (var writer = new ArchiveWriter(output, objects))
            await ArchiveInventory.ScanAsync(source, context, writer, ct);
        return (await AccessAsync(context, job, output.ToArray(), ct))!;
    }

    private Task<byte[]?> AccessAsync(CommandContext context, Guid job, byte[]? bundle, CancellationToken ct) =>
        commands.RunAsync(
            "export.archive.download",
            context,
            async scope =>
            {
                await ArchiveFiles.RequireAsync(scope, "export.run", ct);
                if (
                    !await scope.Db.FirstAsync(
                        $"""
                        SELECT true FROM export_job WHERE org_id={scope.OrgId} AND id={job}
                          AND requested_by={scope.Context.ActorId} AND status='inventoried' FOR UPDATE
                        """,
                        r => r.GetBoolean(0),
                        ct
                    )
                )
                    throw new RuleException("NOT_FOUND", "Choose one of your completed inventories.");
                var path = $"exports/{job}/archive.shopper";
                var saved = await scope.Db.FirstAsync(
                    $"SELECT content FROM archive_file WHERE org_id={scope.OrgId} AND key={path}",
                    r => r.GetFieldValue<byte[]>(0),
                    ct
                );
                if (saved is null && bundle is not null)
                    await scope.Db.ExecuteAsync(
                        $"""
                        INSERT INTO archive_file(org_id,key,content,sha256,bytes)
                        VALUES ({scope.OrgId},{path},{bundle},encode(sha256({bundle}),'hex'),{bundle.Length})
                        """,
                        ct
                    );
                if (
                    saved is null
                    && bundle is null
                    && !await scope.Db.FirstAsync(
                        $"SELECT true FROM archive_key WHERE org_id={scope.OrgId}",
                        r => r.GetBoolean(0),
                        ct
                    )
                )
                {
                    using var key = Key.Create(
                        SignatureAlgorithm.Ed25519,
                        new KeyCreationParameters { ExportPolicy = KeyExportPolicies.AllowPlaintextExport }
                    );
                    var x = Base64Url.EncodeToString(key.PublicKey.Export(KeyBlobFormat.RawPublicKey));
                    var jwk = new JsonObject
                    {
                        ["kty"] = "OKP",
                        ["crv"] = "Ed25519",
                        ["x"] = x,
                        ["d"] = Base64Url.EncodeToString(key.Export(KeyBlobFormat.RawPrivateKey)),
                        ["ext"] = true,
                        ["key_ops"] = new JsonArray("sign"),
                    };
                    await scope.Db.ExecuteAsync(
                        $"INSERT INTO archive_key(org_id,private_key,public_key) VALUES ({scope.OrgId},{jwk.ToJsonString()},{x}) ON CONFLICT(org_id) DO NOTHING",
                        ct
                    );
                }
                var bytes = saved ?? bundle;
                return new Outcome<byte[]?>(
                    bytes,
                    new AuditDetails(new JsonObject { ["jobId"] = job.ToString(), ["bytes"] = bytes?.Length })
                    {
                        Entity = "export_job",
                        EntityId = job,
                    }
                );
            },
            ct
        );
}
