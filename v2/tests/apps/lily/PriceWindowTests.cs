using CushtyUI;
using Shopper.Tests.Support;
using static Shopper.Tests.Tills.WindowTests;

namespace Shopper.Tests.Tills;

public sealed class PriceWindowTests
{
    [Fact]
    public async Task Cashier_can_get_a_manager_at_the_keyboard_without_leaving_the_sale()
    {
        await using var db = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(db);
        await using var box = await Box.StartAsync(db);
        await using var till = await TestTill.EnrolAsync(box, db, shop);
        await till.ReadyAsync();
        await OnItsThread(await till.LeaveAsync(), "Efua Mensah Cashier", "1234", window =>
        {
            window.Key(Keys.F2);
            window.Type(WebCounter.Milo);
            window.Key(Keys.Enter);
            See(window, "Remove Milo tin 400 g");
            window.Key(Keys.O, KeyModifiers.Alt);
            See(window, "Override unit price");
            NothingToTripOn(window);
            window.Type("62");
            window.Key(Keys.Tab);
            window.Type("Damaged label");
            window.Click("Yaw Boateng");
            window.Type("1357");
            window.Key(Keys.Enter);
            See(window, "Milo tin 400 g 62.00 each 62.00");
            window.Key(Keys.D, KeyModifiers.Alt);
            See(window, "Your role cannot discount a sale.");
            window.Key(Keys.F2);
            window.Key(Keys.Enter, KeyModifiers.Ctrl);
            window.Key(Keys.F5);
            See(window, "Next customer");
            var synced = Until.TrueAsync(async () => await db.OneAsync("SELECT count(*) FROM sale WHERE total=620000") == "1");
            window.WaitFor(() => synced.IsCompleted, 22, "the approved sale to reach the box");
            synced.GetAwaiter().GetResult();
        });
    }
}
