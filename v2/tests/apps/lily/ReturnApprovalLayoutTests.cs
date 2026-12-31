using CushtyUI;
using Shopper.Desktop.Features;
using Shopper.Tests.Support;
using static Shopper.Tests.Tills.WindowTests;

namespace Shopper.Tests.Tills;

public sealed class ReturnApprovalLayoutTests
{
    [Fact]
    public async Task Manager_pin_is_fully_visible_above_the_refund_button_before_prompting()
    {
        await using var db = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(db);
        await using var box = await Box.StartAsync(db);
        await using var till = await TestTill.EnrolAsync(box, db, shop);
        await till.Till.SyncOnceAsync();
        var manager = await till.SignInAsync("Ama Owusu", "2468");
        var settings = await till.Till.Settings.ReadAsync();
        await till.Till.Settings.SaveAsync(manager, settings.Value with { RequirePinForReturns = true }, settings.Revision);
        var cashier = await till.ReadyAsync();
        await till.SellAsync(cashier, "6034000120024", 700000);
        await till.Till.SyncOnceAsync();
        var folder = await till.LeaveAsync();
        await Task.Factory.StartNew(
            () =>
            {
                using var fonts = FontLibrary.CreateDefault();
                var app = new TillApp(folder, Path.Combine(folder, "no-older-till"));
                using var window = new HeadlessHost(
                    app,
                    new HeadlessOptions
                    {
                        Width = 1366,
                        Height = 768,
                        Fonts = fonts,
                    }
                );
                See(window, "Efua Mensah Cashier");
                window.Click("Efua Mensah Cashier");
                window.Type("1234");
                window.Key(Keys.Enter);
                See(window, "Ready for the next customer");
                window.Key(Keys.P, KeyModifiers.Alt);
                See(window, "Choose a sale");
                window.Key(Keys.Enter);
                See(window, "Return goods");
                window.Key(Keys.E, KeyModifiers.Alt);
                See(window, "A manager has to allow this return.");
                See(window, "Their PIN");
                See(window, "Refund 68.90");
                window.Settle();
                var pin = window.Find("Their PIN", Role.PasswordText).Bounds;
                var button = window.Find("Refund 68.90", Role.Button).Bounds;
                Assert.True(pin.Height >= 44 && pin.Bottom <= button.Y, $"PIN {pin} is clipped above refund button {button}");
                window.Close();
                app.Closing.GetAwaiter().GetResult();
            },
            TaskCreationOptions.LongRunning
        );
    }
}
