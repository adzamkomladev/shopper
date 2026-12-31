using System.Net.Http.Headers;
using System.Security.Cryptography;
using Shopper.Sync;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

public sealed class ReceiptUploadTests
{
    [Theory]
    [InlineData("auto")]
    [InlineData("us-east-1")]
    public async Task Original_upload_is_private_and_replays_without_another_put_or_audit(string region)
    {
        await using var db = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(db);
        await using var box = await Box.StartAsync(db);
        using var store = new ReceiptBucket(box, region);
        await box.KillAsync();
        await box.StartAsync();
        await using var till = await TestTill.EnrolAsync(box, db, shop);
        var cashier = await till.ReadyAsync();
        var sale = (await till.SellAsync(cashier, WebCounter.Milo, 700_000)).Receipt!.SaleId;
        await till.Till.SyncOnceAsync();
        var file = Convert.FromHexString(await till.OneAsync("SELECT hex(pdf) FROM receipt_output"));
        var hash = Convert.ToHexStringLower(SHA256.HashData(file));
        Assert.Equal(hash, await db.OneAsync("SELECT verified_sha256 FROM asset WHERE purpose = 'sale_receipt'"));
        Assert.Equal(
            await db.OneAsync("SELECT receipt_asset_id FROM sale"),
            await till.OneAsync("SELECT asset_id FROM receipt_output")
        );
        if (!store.Real)
        {
            Assert.Equal(file, store.File);
            Assert.False(store.LeakedDeviceKey);
            Assert.Equal($"/receipts/{till.Till.Register.OrgId}/receipts/{sale}.pdf", store.Path);
        }
        var again = await till.Till.Client.ReceiptGrantAsync(new(sale, file.Length, hash), default);
        Assert.True(again.Linked);
        Assert.Null(again.Url);
        await till.Till.Client.ConfirmReceiptAsync(again.AssetId, default);
        await using var other = await TestTill.EnrolAsync(box, db, shop, "Till 3");
        var stranger = other.Till.Client;
        await RefusedAsync(404, () => stranger.ReceiptGrantAsync(new(sale, file.Length, hash), default));
        await RefusedAsync(404, () => stranger.ConfirmReceiptAsync(again.AssetId, default));
        Assert.Equal("2", await db.OneAsync("SELECT count(*) FROM audit_log WHERE command LIKE 'asset.receipt.%'"));
        Assert.Equal("0", await db.OneAsync("SELECT count(*) FROM audit_log WHERE payload::text LIKE '%X-Amz-Signature%'"));
        using var viewer = new Browser(box.Address);
        await viewer.PostAsync("/sign-in", new { email = "efua@makola.test", password = "makola-cashier" });
        var path = $"/sales/{sale}/receipt.pdf";
        var first = await viewer.ReadAsync(path);
        var pending = await till.Till.Client.ReceiptGrantAsync(new(sale, file.Length, new string('d', 64)), default);
        Assert.NotNull(pending.Url);
        Assert.Equal(first, await viewer.ReadAsync(path));
        await RefusedAsync(409, () => till.Till.Client.ConfirmReceiptAsync(pending.AssetId, default));
        Assert.Equal(first, await viewer.ReadAsync(path));
        await box.KillAsync();
        using var sdc = new FakeSdc();
        box.Sdc = sdc.Address;
        await box.StartAsync();
        await Until.TrueAsync(async () => await db.OneAsync("SELECT status FROM fiscal_doc") == "accepted", () => box.Log);
        await till.Till.SyncOnceAsync();
        var fiscal = await viewer.ReadAsync(path);
        Assert.Contains("SDC-TEST-01", fiscal);
        Assert.Equal(fiscal, await viewer.ReadAsync(path));
    }

    [Fact]
    public async Task A_new_grant_cannot_substitute_or_enlarge_a_registered_object()
    {
        await using var db = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(db);
        await using var box = await Box.StartAsync(db);
        await using var till = await TestTill.EnrolAsync(box, db, shop);
        var who = await till.ReadyAsync();
        var sale = (await till.SellAsync(who, WebCounter.Milo, 700_000)).Receipt!.SaleId;
        await till.Till.SyncOnceAsync();
        await box.KillAsync();
        using var store = new ReceiptBucket(box, "auto");
        await box.StartAsync();
        var client = till.Till.Client;
        var file = Convert.FromHexString(await till.OneAsync("SELECT hex(pdf) FROM receipt_output"));
        var hash = Convert.ToHexStringLower(SHA256.HashData(file));
        await RefusedAsync(413, () => client.ReceiptGrantAsync(new(sale, 1_048_577, hash), default));
        var grant = await client.ReceiptGrantAsync(new(sale, file.Length, hash), default);
        using var direct = new HttpClient();
        foreach (var invalid in new byte[][] { new byte[file.Length], [.. file, 42] })
        {
            using var content = new ByteArrayContent(invalid);
            content.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
            (await direct.PutAsync(grant.Url, content)).EnsureSuccessStatusCode();
            await RefusedAsync(409, () => client.ConfirmReceiptAsync(grant.AssetId, default));
            Assert.Equal("0", await db.OneAsync("SELECT count(receipt_asset_id) FROM sale"));
        }
    }

    private static async Task RefusedAsync(int status, Func<Task> send) =>
        Assert.Equal(status, (await Assert.ThrowsAsync<ServerRefused>(send)).Status);
}
