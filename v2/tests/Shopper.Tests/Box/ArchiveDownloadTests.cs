using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Shopper.Application.Archives;
using Shopper.Contracts;
using Shopper.Persistence.Commands;
using Shopper.Sync;
using Shopper.Tests.Server;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

public sealed class ArchiveDownloadTests
{
    [Fact]
    public async Task Owner_downloads_a_complete_signed_archive_from_browser_and_native_management()
    {
        await using var database = await Database.EmptyAsync();
        await DemoRegister.CreateAsync(database);
        var owner = Guid.Parse(await database.OneAsync("SELECT id FROM \"user\" WHERE email='ama@makola.test'"));
        var org = Guid.Parse(await database.OneAsync("SELECT id FROM org"));
        var passwordHash = await database.OneAsync($"SELECT password FROM account WHERE user_id='{owner}'");
        var pinHash = await database.OneAsync($"SELECT pin_hash FROM cashier_pin WHERE user_id='{owner}'");
        var context = new CommandContext(org, "test") { ActorId = owner };
        var job = Guid.CreateVersion7();
        var exports = new ArchiveExports(new CommandRunner(database.Source, new NoJobs()), database.Source);
        await exports.RequestAsync(context, job, default);
        Assert.Equal("inventoried", await exports.AttemptAsync(context, job, 1, default));
        await using var box = await Box.StartAsync(database);
        using var browser = new Browser(box.Address);
        await browser.PostAsync(
            "/sign-in",
            new
            {
                shopCode = "makola",
                email = "ama@makola.test",
                password = "makola-owner",
            }
        );
        using var page = await browser.GetAsync($"/manage/exports/{job}");
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.EndsWith(
            ".shopper",
            page.Content.Headers.ContentDisposition?.FileNameStar ?? page.Content.Headers.ContentDisposition?.FileName?.Trim('"')
        );
        var web = await page.Content.ReadAsByteArrayAsync();
        Check(web, org, passwordHash, pinHash);
        using var client = new ShopClient(box.Address, new ServerTrust(null));
        var login = await client.ManageAsync("ama@makola.test", "makola-owner", "makola");
        using var http = new HttpClient { BaseAddress = box.Address };
        http.DefaultRequestHeaders.Add(Protocol.SessionHeader, login.Token);
        using var native = await http.GetAsync($"/api/manage/exports/{job}");
        Assert.Equal(HttpStatusCode.OK, native.StatusCode);
        var bytes = await native.Content.ReadAsByteArrayAsync();
        Check(bytes, org, passwordHash, pinHash);
        Assert.Equal(bytes, await client.DownloadExportAsync(job, login.Token));
        Assert.Equal(web, bytes);
        var after = Assert.Single((await client.DeskAsync("exports", "", "", 0, login.Token)).Rows, r => r.Id == job.ToString());
        Assert.DoesNotContain("missing files", after.Detail, StringComparison.OrdinalIgnoreCase);
        var other = Guid.CreateVersion7();
        var foreignJob = Guid.CreateVersion7();
        await database.RunAsync(
            $"INSERT INTO org (id,name) VALUES ('{other}','Other shop'); INSERT INTO export_job (id,org_id,status) VALUES ('{foreignJob}','{other}','inventoried')"
        );
        using var foreign = await http.GetAsync($"/api/manage/exports/{foreignJob}");
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        using var foreignWeb = await browser.GetAsync($"/manage/exports/{foreignJob}");
        Assert.Equal(HttpStatusCode.NotFound, foreignWeb.StatusCode);
        await database.RevokeAsync("export.run");
        using var refused = await http.GetAsync($"/api/manage/exports/{job}");
        Assert.NotEqual(HttpStatusCode.OK, refused.StatusCode);
        using var refusedWeb = await browser.GetAsync($"/manage/exports/{job}");
        Assert.NotEqual(HttpStatusCode.OK, refusedWeb.StatusCode);
    }

    [Fact]
    public async Task Native_management_proof_can_download_its_inventoried_job()
    {
        await using var database = await Database.EmptyAsync();
        await DemoRegister.CreateAsync(database);
        var owner = Guid.Parse(await database.OneAsync("SELECT id FROM \"user\" WHERE email='ama@makola.test'"));
        var org = Guid.Parse(await database.OneAsync("SELECT id FROM org"));
        var job = Guid.CreateVersion7();
        var exports = new ArchiveExports(new CommandRunner(database.Source, new NoJobs()), database.Source);
        var context = new CommandContext(org, "test") { ActorId = owner };
        await exports.RequestAsync(context, job, default);
        Assert.Equal("inventoried", await exports.AttemptAsync(context, job, 1, default));
        await using var box = await Box.StartAsync(database);
        using var client = new ShopClient(box.Address, new ServerTrust(null));
        var login = await client.ManageAsync("ama@makola.test", "makola-owner", "makola");
        using var http = new HttpClient { BaseAddress = box.Address };
        http.DefaultRequestHeaders.Add(Protocol.SessionHeader, login.Token);
        using var response = await http.GetAsync($"/api/manage/exports/{job}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var hash = await database.OneAsync($"SELECT password FROM account WHERE user_id='{owner}'");
        var pin = await database.OneAsync($"SELECT pin_hash FROM cashier_pin WHERE user_id='{owner}'");
        Check(await response.Content.ReadAsByteArrayAsync(), org, hash, pin);
    }

    [Fact]
    public async Task Posting_the_download_action_does_not_start_another_inventory()
    {
        await using var database = await Database.EmptyAsync();
        await DemoRegister.CreateAsync(database);
        var owner = Guid.Parse(await database.OneAsync("SELECT id FROM \"user\" WHERE email='ama@makola.test'"));
        var org = Guid.Parse(await database.OneAsync("SELECT id FROM org"));
        var job = Guid.CreateVersion7();
        var exports = new ArchiveExports(new CommandRunner(database.Source, new NoJobs()), database.Source);
        var context = new CommandContext(org, "test") { ActorId = owner };
        await exports.RequestAsync(context, job, default);
        Assert.Equal("inventoried", await exports.AttemptAsync(context, job, 1, default));
        await using var box = await Box.StartAsync(database);
        using var client = new ShopClient(box.Address, new ServerTrust(null));
        var login = await client.ManageAsync("ama@makola.test", "makola-owner", "");
        var row = Assert.Single((await client.DeskAsync("exports", "", "", 0, login.Token)).Rows, r => r.Id == job.ToString());
        Assert.Contains(row.Actions, a => a.Key == "download");
        await Assert.ThrowsAsync<ServerRefused>(() =>
            client.SubmitAsync(
                new DeskEdit("exports", "download", Guid.CreateVersion7(), row.Id, row.Version, new()),
                login.Token
            )
        );
        Assert.Equal("1", await database.OneAsync("SELECT count(*) FROM export_job"));
    }

    private static void Check(byte[] bytes, Guid org, string passwordHash, string pinHash)
    {
        using var archive = new ZipArchive(new MemoryStream(bytes));
        var manifestEntry = Assert.Single(archive.Entries, x => x.FullName == "manifest.json");
        var signature = Assert.Single(archive.Entries, x => x.FullName == "manifest.sig");
        Assert.True(signature.Length > 0);
        using var reader = new StreamReader(manifestEntry.Open());
        var manifest = JsonNode.Parse(reader.ReadToEnd())!;
        Assert.Equal(org.ToString(), manifest["org"]!["id"]!.GetValue<string>());
        Assert.Equal(1, manifest["archive_format"]!.GetValue<int>());
        Assert.NotEmpty(manifest["public_key"]!.GetValue<string>());
        var listed = manifest["tables"]!
            .AsObject()
            .SelectMany(t => t.Value!["files"]!.AsArray())
            .Concat(manifest["blobs"]!.AsArray())
            .ToArray();
        foreach (var part in listed)
        {
            var entry = Assert.Single(archive.Entries, x => x.FullName == part!["path"]!.GetValue<string>());
            using var stream = entry.Open();
            using var content = new MemoryStream();
            stream.CopyTo(content);
            var text = System.Text.Encoding.UTF8.GetString(content.ToArray());
            Assert.DoesNotContain(passwordHash, text);
            Assert.DoesNotContain(pinHash, text);
            Assert.Equal(part!["bytes"]!.GetValue<long>(), content.Length);
            Assert.Equal(part["sha256"]!.GetValue<string>(), Convert.ToHexStringLower(SHA256.HashData(content.ToArray())));
        }
        Assert.Equal(listed.Length + 2, archive.Entries.Count);
        Assert.Null(manifest["tables"]!["cashier_pin"]);
        Assert.Null(manifest["tables"]!["archive_key"]);
        foreach (var entry in archive.Entries.Where(x => x.FullName.StartsWith("tables/account/", StringComparison.Ordinal)))
        {
            using var account = new StreamReader(entry.Open());
            foreach (var line in account.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var row = JsonNode.Parse(line)!;
                Assert.Null(row["password"]);
                Assert.Null(row["access_token"]);
                Assert.Null(row["refresh_token"]);
                Assert.Null(row["id_token"]);
            }
        }
    }
}
