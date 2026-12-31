using Shopper.Desktop.Storage;
using Shopper.Tests.Support;

namespace Shopper.Tests.Tills;

/// <summary>A page can be halfway through reading its basket when the cashier exits Shopper.</summary>
public sealed class CloseWindowTests
{
    [Fact]
    public async Task Closing_drains_the_last_scan_and_reports_a_late_view_read_as_a_store_error()
    {
        await using var db = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(db);
        await using var box = await Box.StartAsync(db);
        await using var till = await TestTill.EnrolAsync(box, db, shop);
        var cashier = await till.ReadyAsync();
        var old = till.Till.Settings;
        var scan = till.Counter.ScanAsync(cashier, WebCounter.Milo);
        await till.RestartAsync();
        var saved = await scan;
        await Assert.ThrowsAsync<LocalStoreException>(() => old.ReadAsync());
        var again = await till.Counter.ReadAsync(cashier);
        Assert.Equal(saved.Id, again.Id);
        Assert.Equal(689_000, again.Quote.Totals.Gross);
    }
}
