using CushtyUI;
using Shopper.Tests.Support;
using static Shopper.Tests.Tills.WindowTests;

namespace Shopper.Tests.Tills;

/// <summary>The end of a shift in the window, by keyboard, with the box away.</summary>
public sealed class DrawerWindowTests
{
    [Fact]
    public async Task The_till_accepts_negative_terminal_totals_but_not_negative_cash()
    {
        await using var db = await Database.EmptyAsync();
        await using var till = await NativeShiftWindowTests.OfflineAsync(db);
        await OnItsThread(till.Folder, "Efua Mensah Cashier", "1234", window =>
        {
            window.Key(Keys.H, KeyModifiers.Alt);
            See(window, "Count the drawer");
            window.Key(Keys.F5);
            See(window, "Finish the count");
            window.Settle();
            window.Type("-1");
            window.Key(Keys.F5);
            See(window, "Type a whole number.");
            window.Key(Keys.A, KeyModifiers.Ctrl);
            window.Type("10");
            window.Focus("Card machine total");
            window.Type("200.005");
            window.Key(Keys.F5);
            See(window, "Use whole pesewas, like -12.50.");
            window.Key(Keys.A, KeyModifiers.Ctrl);
            window.Type("-1.50");
            window.Focus("MoMo total");
            window.Type("-0.50");
            window.Key(Keys.F5);
            See(window, "Is the count finished?");
            window.Click("Yes, it is finished");
            See(window, "Close the shift");
        });
    }

    [Fact]
    public async Task Signing_out_while_the_close_is_on_disk_keeps_the_report_off_the_sign_in_screen()
    {
        await using var db = await Database.EmptyAsync();
        await using var till = await NativeShiftWindowTests.OfflineAsync(db, counted: true);
        await Task.Factory.StartNew(() => Finish(till.Folder), TaskCreationOptions.LongRunning).Unwrap();
        var after = await TestTill.OpenAsync(till.Folder);
        Assert.Equal("closed", await after.OneAsync("SELECT status FROM shift"));
        await after.LeaveAsync();
    }

    private static Task Finish(string folder)
    {
        using var fonts = FontLibrary.CreateDefault();
        var app = new Shopper.Desktop.Features.TillApp(folder, Path.Combine(folder, "no-older-till"));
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
        See(window, "A manager has to allow this difference.");
        See(window, "Yaw Boateng");
        window.Click("Yaw Boateng");
        window.Settle();
        window.Type("1357");

        using var resume = new ManualResetEventSlim();
        var store = app.Till!.Store;
        var waiting = store.ReadAsync(_ => resume.Wait(TimeSpan.FromSeconds(15)));
        window.Key(Keys.Enter);
        window.Key(Keys.L, KeyModifiers.Ctrl | KeyModifiers.Shift);
        resume.Set();
        var saved = store.ReadAsync(db =>
        {
            using var command = db.CreateCommand();
            command.CommandText = "SELECT status FROM shift";
            return command.ExecuteScalar();
        });
        window.WaitFor(() => saved.IsCompleted && waiting.IsCompleted, 15, "the shift to close");
        See(window, "Efua Mensah Cashier");
        window.Settle();
        Assert.Empty(window.FindAll("Shift closed"));
        window.Close();
        return app.Closing;
    }
}
