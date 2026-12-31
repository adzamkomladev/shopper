using System.IO.Compression;
using System.Security.Cryptography;
using Shopper.Application.Archives;
using Shopper.Persistence.Commands;
using Shopper.Sync;
using Shopper.Tests.Server;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

public sealed class ArchiveLegacyKybTests
{
    [Fact]
    public async Task Signed_archive_includes_referenced_legacy_evidence_and_excludes_abandoned_grants()
    {
        await using var database = await Database.EmptyAsync();
        var (_, register) = await DemoRegister.CreateAsync(database);
        var org = register.Scope.OrgId;
        var ids = Enumerable.Range(0, 3).Select(_ => Guid.CreateVersion7()).ToArray();
        var bytes = "%PDF-1.4 legacy evidence"u8.ToArray();
        var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
        await database.RunAsync(
            string.Join(
                "\n",
                ids.Select(id => $"""
                    INSERT INTO asset(id,org_id,purpose,visibility,bucket,key,file_name,content_type,size_bytes,sha256,verified_sha256)
                    VALUES('{id}','{org}','kyb_document','private','receipts','receipts/kyb/{id}','evidence.pdf','application/pdf',{bytes.Length},'{hash}',NULL);
                    """
                )
            )
        );
        await database.RunAsync(
            $$"""
            INSERT INTO kyb_case(org_id,business_name,documents,directors)
            VALUES('{{org}}','Legacy shop','[{"assetId":"{{ids[0]}}"}]'::jsonb,'[{"cardAssetId":"{{ids[1]}}"}]'::jsonb)
            """
        );
        await using var box = await Box.StartAsync(database);
        using var store = new OfficeBucket(box);
        foreach (var id in ids)
            store.Put(org, id, bytes);
        await box.KillAsync();
        await box.StartAsync();
        var owner = Guid.Parse(await database.OneAsync("SELECT id FROM \"user\" WHERE email='ama@makola.test'"));
        var job = Guid.CreateVersion7();
        var context = new CommandContext(org, "test") { ActorId = owner };
        var exports = new ArchiveExports(new CommandRunner(database.Source, new NoJobs()), database.Source);
        await exports.RequestAsync(context, job, default);
        Assert.Equal("inventoried", await exports.AttemptAsync(context, job, 1, default));
        using var client = new ShopClient(box.Address, new ServerTrust(null));
        var login = await client.ManageAsync("ama@makola.test", "makola-owner", "");
        using var archive = new ZipArchive(new MemoryStream(await client.DownloadExportAsync(job, login.Token)));
        foreach (var id in ids.Take(2))
        {
            var entry = Assert.Single(archive.Entries, x => x.FullName == $"blobs/receipts/kyb/{id}");
            using var source = entry.Open();
            using var content = new MemoryStream();
            await source.CopyToAsync(content);
            Assert.Equal(bytes, content.ToArray());
        }
        Assert.Null(archive.GetEntry($"blobs/receipts/kyb/{ids[2]}"));
        Assert.NotNull(archive.GetEntry("manifest.sig"));
    }
}
