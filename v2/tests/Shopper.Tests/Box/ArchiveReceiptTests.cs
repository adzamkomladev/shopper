using System.IO.Compression;
using Shopper.Application.Archives;
using Shopper.Persistence.Commands;
using Shopper.Sync;
using Shopper.Tests.Server;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

public sealed class ArchiveReceiptTests
{
    [Fact]
    public async Task Signed_archive_contains_the_verified_original_receipt_and_refuses_changed_object_bytes()
    {
        await using var database = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        using var store = new ReceiptBucket(box, "auto");
        await box.KillAsync();
        await box.StartAsync();
        await using var till = await TestTill.EnrolAsync(box, database, shop);
        var cashier = await till.ReadyAsync();
        var sale = (await till.SellAsync(cashier, WebCounter.Milo, 700_000)).Receipt!.SaleId;
        await till.Till.SyncOnceAsync();
        var pdf = Convert.FromHexString(await till.OneAsync("SELECT hex(pdf) FROM receipt_output"));
        Assert.Equal(pdf, store.File);
        var owner = Guid.Parse(await database.OneAsync("SELECT id FROM \"user\" WHERE email='ama@makola.test'"));
        var org = Guid.Parse(await database.OneAsync("SELECT id FROM org"));
        var job = Guid.CreateVersion7();
        var context = new CommandContext(org, "test") { ActorId = owner };
        var exports = new ArchiveExports(new CommandRunner(database.Source, new NoJobs()), database.Source);
        await exports.RequestAsync(context, job, default);
        Assert.Equal("inventoried", await exports.AttemptAsync(context, job, 1, default));
        using var client = new ShopClient(box.Address, new ServerTrust(null));
        var login = await client.ManageAsync("ama@makola.test", "makola-owner", "");
        store.Put(store.Path!, new byte[pdf.Length]);
        await Assert.ThrowsAsync<ServerRefused>(() => client.DownloadExportAsync(job, login.Token));
        store.Put(store.Path!, pdf);
        var bytes = await client.DownloadExportAsync(job, login.Token);
        using var archive = new ZipArchive(new MemoryStream(bytes));
        var entry = Assert.Single(archive.Entries, x => x.FullName == $"blobs/receipts/{sale}.pdf");
        using var source = entry.Open();
        using var content = new MemoryStream();
        await source.CopyToAsync(content);
        Assert.Equal(pdf, content.ToArray());
        Assert.NotNull(archive.GetEntry("manifest.sig"));
    }
}
