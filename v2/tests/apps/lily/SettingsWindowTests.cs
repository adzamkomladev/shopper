using CushtyUI;
using Shopper.Desktop.Features;
using Shopper.Tests.Support;
using static Shopper.Tests.Tills.WindowTests;

namespace Shopper.Tests.Tills;

/// <summary>A manager connects a printer, and the paper follows the sale, in the till's own window.</summary>
public sealed class SettingsWindowTests
{
    [Fact]
    public async Task A_manager_adds_a_printer_and_the_next_receipt_comes_out_of_it()
    {
        await using var database = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        await using var till = await TestTill.EnrolAsync(box, database, shop);
        await using var printer = new FakePrinter();
        await till.ReadyAsync("Yaw Boateng", "1357");
        var folder = await till.LeaveAsync();
        await Task.Factory.StartNew(() => Walk(folder, printer), TaskCreationOptions.LongRunning);

        Assert.Contains("Printer test", printer.Jobs[0].Text, StringComparison.Ordinal);
        Assert.Contains("BR01-", printer.Jobs[1].Text, StringComparison.Ordinal);
        Assert.Contains("*** REPRINT ***", printer.Jobs[2].Text, StringComparison.Ordinal);
        Assert.Equal((1, 0), (printer.Jobs[1].Kicks, printer.Jobs[2].Kicks));
        Assert.Equal(3, printer.Jobs.Count);
    }

    [Fact]
    public async Task A_manager_can_set_a_stricter_shift_limit_for_this_till_even_offline()
    {
        await using var database = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        await using var till = await TestTill.EnrolAsync(box, database, shop);
        var manager = await till.ReadyAsync("Yaw Boateng", "1357");
        var folder = await till.LeaveAsync();
        await box.KillAsync();
        await OnItsThread(folder, "Yaw Boateng Admin", "1357", window =>
        {
            window.Key(Keys.T, KeyModifiers.Alt);
            See(window, "Shift difference allowed, GH₵");
            window.TypeInto("Shift difference allowed, GH₵", "9999");
            window.Key(Keys.F5);
            See(window, "Enter an amount from 0 to 1,000.00.");
            NothingToTripOn(window);
            window.Key(Keys.A, KeyModifiers.Ctrl);
            window.Type("0.50");
            window.Key(Keys.F5);
            See(window, "Settings saved");
            NothingToTripOn(window);
        });
        var after = await TestTill.OpenAsync(folder);
        try
        {
            Assert.Equal(
                "50000|5000",
                await after.OneAsync(
                    "SELECT payload ->> '$.varianceThreshold.before', payload ->> '$.varianceThreshold.after' FROM till_audit WHERE command='till.settings.save'"
                )
            );
            var shifts = after.Till.Shifts;
            await shifts.CountAsync(manager, NativeShiftCloseTests.Count((2_000_000, 1), (10_000, 1)));
            var decision = await shifts.CountedAsync(manager);
            Assert.Equal(5_000, decision.Threshold);
            Assert.True(decision.NeedsManager);
        }
        finally
        {
            await after.LeaveAsync();
        }
    }

    private static void Walk(string folder, FakePrinter printer)
    {
        using var fonts = FontLibrary.CreateDefault();
        var app = new TillApp(folder, Path.Combine(folder, "no-older-till"));
        var options = new HeadlessOptions
        {
            Width = 1024,
            Height = 700,
            Fonts = fonts,
        };
        using var window = new HeadlessHost(app, options);
        See(window, "Yaw Boateng Admin");
        window.Click("Yaw Boateng Admin");
        window.Type("1357");
        window.Key(Keys.Enter);
        See(window, "Ready for the next customer");

        window.Key(Keys.T, KeyModifiers.Alt);
        See(window, "Receipts are kept on this till and not printed.");
        NothingToTripOn(window);
        window.Click("Epson");
        window.Settle();
        window.Type("999.1.1.1");
        window.Key(Keys.F5);
        See(window, "Enter an IP address like 192.168.1.50 or a host name.");
        NothingToTripOn(window);
        // The box that is wrong has the keyboard.
        window.Key(Keys.A, KeyModifiers.Ctrl);
        window.Type("127.0.0.1");
        window.Key(Keys.Tab);
        window.Key(Keys.A, KeyModifiers.Ctrl);
        window.Type($"{printer.Port}");
        window.Click("Print a test page");
        See(window, "Sent a test page to the printer");
        window.Key(Keys.F5);
        See(window, "Settings saved");
        NothingToTripOn(window);

        window.Key(Keys.D2, KeyModifiers.Ctrl);
        See(window, "Ready for the next customer");
        window.Type("6034000120024");
        window.Key(Keys.Enter);
        See(window, "Remove Milo tin 400 g");
        window.Key(Keys.F5);
        window.Settle();
        window.Key(Keys.Enter);
        See(window, "Print another copy");
        NothingToTripOn(window);
        window.Key(Keys.R, KeyModifiers.Alt);
        window.WaitFor(() => printer.Jobs.Count == 3, 10, "the second copy");

        // A look at another screen, and back: the next customer's first item still lands.
        window.Key(Keys.P, KeyModifiers.Alt);
        See(window, "Choose a sale");
        window.Click("Checkout");
        See(window, "Next customer");
        window.Type("6034000120024");
        window.Key(Keys.Enter);
        See(window, "Remove Milo tin 400 g");
    }
}
