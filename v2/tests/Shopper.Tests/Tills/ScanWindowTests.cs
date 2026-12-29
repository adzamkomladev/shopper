using CushtyUI;
using Shopper.Tests.Support;
using static Shopper.Tests.Tills.WindowTests;

namespace Shopper.Tests.Tills;

public sealed class ScanWindowTests
{
    [Fact]
    public async Task A_scanned_pack_keeps_its_quantity_when_the_code_includes_letters_offline()
    {
        await using var db = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(db);
        await PackLabels.SeedAsync(db);
        await using var box = await Box.StartAsync(db);
        await using var till = await TestTill.EnrolAsync(box, db, shop);
        await till.ReadyAsync();
        await box.KillAsync();
        var folder = await till.LeaveAsync();
        await OnItsThread(folder, "Efua Mensah Cashier", "1234", window =>
        {
            window.Type("TRAY-6");
            window.Key(Keys.Enter);
            See(window, "Remove Milo tin 400 g");
            See(window, "Charge 413.40");
            Assert.NotEmpty(window.FindAll("F1"));
            Assert.NotEmpty(window.FindAll("F5"));
        });
    }

    [Fact]
    public async Task The_touched_line_stays_visible_when_scanning_past_the_end_of_the_window()
    {
        await using var db = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(db);
        await using var box = await Box.StartAsync(db);
        await using var till = await TestTill.EnrolAsync(box, db, shop);
        await till.ReadyAsync();
        var folder = await till.LeaveAsync();
        await OnItsThread(folder, "Efua Mensah Cashier", "1234", window =>
        {
            foreach (
                var code in new[]
                {
                    "6001240100011",
                    "6001240100028",
                    "6034000120017",
                    WebCounter.Milo,
                    "6034000120031",
                    "6034000120048",
                    "5010029000016",
                    "8712566451678",
                    "6034000120055",
                }
            )
            {
                window.Type(code);
                window.Key(Keys.Enter);
            }
            See(window, "Remove Tea bread, large");
            window.Settle();
            var basket = window.Find("Basket").Bounds;
            Assert.True(window.Find("Remove Tea bread, large").Bounds.Bottom <= basket.Bottom);
            window.Type("6001240100011");
            window.Key(Keys.Enter);
            window.WaitFor(() => window.Find("Remove Royal Aroma rice 5 kg").Bounds.Y >= basket.Y, 5, "the repeated item");
            Assert.Equal("Scan or search", window.Focused?.Name);
        });
    }
}
