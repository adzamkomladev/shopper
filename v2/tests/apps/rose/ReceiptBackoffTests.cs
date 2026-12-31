using Shopper.Desktop.Storage;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

/// <summary>Receipts that cannot be stored wait longer each time, so an idle till's audit stays small.</summary>
public sealed class ReceiptBackoffTests
{
    private const string Failures = "SELECT count(*) FROM till_audit WHERE command='receipt.upload.failed'";

    [Fact]
    public async Task Storage_that_is_off_pauses_every_receipt_and_not_only_the_one_tried()
    {
        await using var db = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(db);
        await using var box = await Box.StartAsync(db);
        await using var till = await TestTill.EnrolAsync(box, db, shop);
        var cashier = await till.ReadyAsync();
        for (var sold = 0; sold < 3; sold++)
        {
            await till.SellAsync(cashier, WebCounter.Milo, 700_000);
            await till.Till.SyncOnceAsync();
        }
        await till.Till.SyncOnceAsync();

        Assert.Equal("3", await db.OneAsync("SELECT count(*) FROM sale"));
        Assert.Equal("1", await till.OneAsync(Failures));
        Assert.Equal(
            "STORAGE_OFF",
            await till.OneAsync("SELECT json_extract(payload,'$.reason') FROM till_audit WHERE command='receipt.upload.failed'")
        );
    }

    [Theory]
    [InlineData(0, 60)]
    [InlineData(3, 480)]
    [InlineData(500, 3600)]
    public async Task Each_failure_waits_twice_as_long_up_to_an_hour(int attempts, int seconds)
    {
        await using var db = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(db);
        await using var box = await Box.StartAsync(db);
        // The box signs uploads for a store that has gone away.
        new ReceiptBucket(box, "auto").Dispose();
        await box.KillAsync();
        await box.StartAsync();
        await using var till = await TestTill.EnrolAsync(box, db, shop);
        await till.SellAsync(await till.ReadyAsync(), WebCounter.Milo, 700_000);
        await till.Till.Store.WriteAsync(local => local.Execute($"UPDATE receipt_output SET upload_attempts={attempts}"));

        var before = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        await till.Till.SyncOnceAsync();
        var after = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        Assert.Equal($"{attempts + 1}", await till.OneAsync("SELECT upload_attempts FROM receipt_output"));
        var next = long.Parse(await till.OneAsync("SELECT next_upload_at FROM receipt_output"));
        Assert.InRange(next, before + seconds * 1000L, after + seconds * 1000L);
        await till.Till.SyncOnceAsync();
        Assert.Equal("1", await till.OneAsync(Failures));
    }
}
