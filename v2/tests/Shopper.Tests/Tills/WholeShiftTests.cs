using CushtyUI;
using Shopper.Desktop.Features;
using Shopper.Tests.Support;
using static Shopper.Tests.Tills.WindowTests;

namespace Shopper.Tests.Tills;

public sealed class WholeShiftTests
{
    [Fact]
    public async Task One_cashier_window_from_opening_to_printing_return_and_close()
    {
        await using var database = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(database);
        await database.GrantAsync("stock.read");
        await using var box = await Box.StartAsync(database);
        await using var till = await TestTill.EnrolAsync(box, database, shop);
        await using var printer = new FakePrinter();
        await till.Till.SyncOnceAsync();
        var owner = await till.SignInAsync("Ama Owusu", "2468");
        var settings = await till.Till.Settings.ReadAsync();
        await till.Till.Settings.SaveAsync(
            owner,
            settings.Value with
            {
                RequirePinForReturns = true,
                PrintAutomatically = true,
                Printer = new("epson", new("network", "127.0.0.1", printer.Port)),
            },
            settings.Revision
        );
        var folder = await till.LeaveAsync();
        await Task.Factory.StartNew(() => Work(folder, database), TaskCreationOptions.LongRunning).Unwrap();
        var drawer = await printer.JobAsync(1);
        Assert.Equal(1, drawer.Kicks);
        var sale = await printer.JobAsync(2);
        Assert.Equal(1, sale.Kicks);
        Assert.Contains("Milo", sale.Text);
        Assert.Equal("1", await database.OneAsync("SELECT count(*) FROM sale"));
        Assert.Equal("1", await database.OneAsync("SELECT count(*) FROM refund WHERE approver_id IS NOT NULL"));
        Assert.Equal(
            ["2000000|2000000"],
            await database.RowsAsync("SELECT concat_ws('|',expected_cash,declared_cash) FROM shift")
        );
        Assert.Equal("Make change", await database.OneAsync("SELECT reason FROM shift_movement WHERE kind='no_sale'"));
        Assert.Equal("0", await database.OneAsync("SELECT sum(amount) FROM journal_line"));
    }

    private static Task Work(string folder, Database database)
    {
        using var fonts = FontLibrary.CreateDefault();
        var app = new TillApp(folder, Path.Combine(folder, "no-older-till"));
        using var window = new HeadlessHost(
            app,
            new HeadlessOptions
            {
                Width = 1024,
                Height = 700,
                Fonts = fonts,
            }
        );
        See(window, "Efua Mensah Cashier");
        window.Click("Efua Mensah Cashier");
        window.Type("1234");
        window.Key(Keys.Enter);
        See(window, "Cash in the drawer, GH₵");
        window.Type("200");
        window.Key(Keys.Enter);
        See(window, "Ready for the next customer");
        window.Key(Keys.F1);
        See(window, "Keyboard shortcuts");
        NothingToTripOn(window);
        window.Key(Keys.Escape);
        window.Settle();
        window.Key(Keys.F10);
        See(window, "Register status");
        See(window, "Sync now", Role.Button);
        NothingToTripOn(window);
        window.Click("Sync now");
        window.Key(Keys.Escape);
        window.Settle();
        Assert.Empty(window.FindAll("Register status"));
        window.Key(Keys.J, KeyModifiers.Alt);
        See(window, "Open without a sale");
        window.Type("Make change");
        window.Key(Keys.Enter);
        See(window, "Drawer request sent");
        window.Key(Keys.S, KeyModifiers.Alt);
        See(window, "Ready for the next customer");
        window.Key(Keys.F2);
        window.Type("6034000120024");
        window.Key(Keys.Enter);
        See(window, "Remove Milo tin 400 g");
        window.Key(Keys.F6);
        window.Settle();
        window.Type("Auntie Esi");
        window.Key(Keys.Enter);
        See(window, "Go on with Auntie Esi");
        window.Key(Keys.F7);
        window.Settle();
        window.Key(Keys.Enter);
        See(window, "Remove Milo tin 400 g");
        window.Key(Keys.D4, KeyModifiers.Ctrl);
        See(window, "Your role can see stock records. A manager can count and receive goods.");
        Assert.Empty(window.FindAll("Count"));
        window.Key(Keys.T, KeyModifiers.Alt);
        window.Settle();
        Assert.Empty(window.FindAll("Settings"));
        window.Key(Keys.S, KeyModifiers.Alt);
        See(window, "Remove Milo tin 400 g");
        window.Key(Keys.Enter, KeyModifiers.Ctrl);
        window.Settle();
        Assert.Equal("Cash received, GH₵", window.Focused?.Name);
        window.Type("70");
        window.Key(Keys.F5);
        See(window, "Next customer");
        window.Key(Keys.P, KeyModifiers.Alt);
        See(window, "Choose a sale");
        window.Key(Keys.Enter);
        See(window, "Return goods", Role.Button);
        window.Key(Keys.E, KeyModifiers.Alt);
        See(window, "A manager has to allow this return.");
        window.Type("Damaged tin");
        window.Key(Keys.F5);
        See(window, "The manager types their PIN.");
        window.Type("2468");
        window.Key(Keys.Enter);
        See(window, "Give back in cash");
        window.Key(Keys.H, KeyModifiers.Alt);
        See(window, "Count the drawer");
        window.Key(Keys.F5);
        See(window, "Finish the count");
        window.Settle();
        window.Type("1");
        window.Key(Keys.F5);
        See(window, "Is the count finished?");
        window.Settle();
        window.Key(Keys.Tab);
        window.Key(Keys.Enter);
        See(window, "Close the shift");
        window.Key(Keys.F5);
        See(window, "Shift closed");
        var synced = Until.TrueAsync(async () => await database.OneAsync("SELECT count(*) FROM shift") == "1");
        window.WaitFor(() => synced.IsCompleted, 22, "sale, refund and shift to reach the box");
        synced.GetAwaiter().GetResult();
        window.Close();
        return app.Closing;
    }
}
