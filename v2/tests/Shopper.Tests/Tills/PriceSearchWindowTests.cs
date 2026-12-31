using CushtyUI;
using Shopper.Tests.Support;
using static Shopper.Tests.Tills.WindowTests;

namespace Shopper.Tests.Tills;

public sealed class PriceSearchWindowTests
{
    [Fact]
    public async Task Fast_search_and_enter_never_selects_the_previous_list_result()
    {
        await using var db = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(db);
        await using var box = await Box.StartAsync(db);
        await using var till = await TestTill.EnrolAsync(box, db, shop);
        await till.ReadyAsync("Yaw Boateng", "1357");
        await OnItsThread(await till.LeaveAsync(), "Yaw Boateng Admin", "1357", window =>
        {
            window.Key(Keys.D3, KeyModifiers.Ctrl);
            See(window, "Annapurna iodated salt 1 kg SALT-1KG 8.00 each", Role.Option);
            window.Type("MILO-400");
            window.Key(Keys.Enter);
            See(window, "Milo tin 400 g", Role.Text);
            Assert.Empty(window.FindAll("Annapurna iodated salt 1 kg", Role.Text));
        });
    }
}
