using CushtyUI;
using Shopper.Tests.Support;
using static Shopper.Tests.Tills.WindowTests;

namespace Shopper.Tests.Tills;

/// <summary>The end of a shift in the window, by keyboard, with the box away.</summary>
public sealed class NativeShiftWindowTests
{
    private const string Milo = "6034000120024";

    [Fact]
    public async Task A_cashier_drops_cash_counts_blind_and_closes_and_the_basket_waits_for_the_next_shift()
    {
        await using var database = await Database.EmptyAsync();
        await using var till = await OfflineAsync(database);
        await OnItsThread(till.Folder, "Efua Mensah Cashier", "1234", window =>
        {
            window.Type(Milo);
            window.Key(Keys.Enter);
            See(window, "Remove Milo tin 400 g");
            window.Key(Keys.K, KeyModifiers.Alt);
            See(window, "Take cash out");
            NothingToTripOn(window);
            window.Type("500");
            window.Key(Keys.Enter);
            See(window, "GH₵ 500.00 taken out of the drawer");

            // No figure on this screen tells a cashier what to find.
            window.Key(Keys.H, KeyModifiers.Alt);
            See(window, "Count the drawer");
            Assert.Empty(window.FindAll("Expected in the drawer"));
            NothingToTripOn(window);
            window.Key(Keys.F5);
            See(window, "Finish the count");
            NothingToTripOn(window);
            // Seven 200s, two 50s: 1,500.00 where 1,500.00 is left.
            window.Settle();
            window.Type("7");
            window.Key(Keys.Enter);
            window.Type("0");
            window.Key(Keys.Enter);
            window.Type("2");
            See(window, "GH₵ 1,500.00 counted");
            window.Key(Keys.F5);
            See(window, "Is the count finished?");
            NothingToTripOn(window);
            window.Click("Yes, it is finished");
            window.WaitFor(() => window.FindAll("Count the drawer").Count > 0 || window.FindAll("Close the shift").Count > 0);
            Assert.Empty(window.FindAll("Count the drawer"));
            See(window, "Close the shift");
            Assert.Empty(window.FindAll("Expected"));
            NothingToTripOn(window);

            // Nothing sells between the count and the close, whatever screen is open.
            window.Key(Keys.D2, KeyModifiers.Ctrl);
            See(window, "Remove Milo tin 400 g");
            window.Key(Keys.F5);
            window.Settle();
            window.Type("70");
            window.Key(Keys.F5);
            See(window, "The drawer is already counted. Close that shift first.");
            window.Key(Keys.H, KeyModifiers.Alt);
            See(window, "Close the shift");
            window.Key(Keys.F5);
            See(window, "Shift closed");
            Assert.Empty(window.FindAll("Checkout"));
            NothingToTripOn(window);

            window.Click("Open the next shift");
            See(window, "Open a shift");
            window.Settle();
            window.Type("0");
            window.Key(Keys.Enter);
            See(window, "Remove Milo tin 400 g");
        });
        var after = await TestTill.OpenAsync(till.Folder);
        Assert.Equal(["closed", "open"], await after.RowsAsync("SELECT status FROM shift ORDER BY id"));
        await after.LeaveAsync();
    }

    [Fact]
    public async Task A_large_difference_survives_a_restart_and_closes_with_a_managers_pin()
    {
        await using var database = await Database.EmptyAsync();
        // Efua counted 1,000.00 where 2,000.00 should be, then the till was switched off.
        await using var till = await OfflineAsync(database, counted: true);
        await Task.Factory.StartNew(() => Approve(till.Folder), TaskCreationOptions.LongRunning).Unwrap();
        var after = await TestTill.OpenAsync(till.Folder);
        Assert.Equal("closed|1", await after.OneAsync("SELECT status, approver_id IS NOT NULL FROM shift"));
        await after.LeaveAsync();
    }

    [Fact]
    public async Task A_manager_reads_the_totals_so_far_and_an_earlier_z()
    {
        await using var database = await Database.EmptyAsync();
        await using var till = await OfflineAsync(database, closed: true);
        await OnItsThread(till.Folder, "Yaw Boateng Admin", "1357", window =>
        {
            window.Key(Keys.H, KeyModifiers.Alt);
            See(window, "Expected in the drawer");
            NothingToTripOn(window);
            window.Key(Keys.D2, KeyModifiers.Alt);
            See(window, "Waiting to send");
            See(window, "Short 5.00");
            NothingToTripOn(window);
        });
    }

    private static Task Approve(string folder)
    {
        using var fonts = FontLibrary.CreateDefault();
        var app = new Shopper.Desktop.Features.TillApp(folder, Path.Combine(folder, "no-older-till"));
        var options = new HeadlessOptions
        {
            Width = 1024,
            Height = 700,
            Fonts = fonts,
        };
        using var window = new HeadlessHost(app, options);
        See(window, "Efua Mensah Cashier");
        window.Click("Efua Mensah Cashier");
        window.Type("1234");
        window.Key(Keys.Enter);
        // Straight to the one thing this till can still do.
        See(window, "A manager has to allow this difference.");
        Assert.Empty(window.FindAll("This till does not know any manager’s PIN yet. Connect it to the shop’s server once."));
        Assert.Single(window.FindAll("Ama Owusu"));
        Assert.Equal("Ama Owusu", window.Focused?.Name);
        NothingToTripOn(window);
        window.Key(Keys.F5);
        See(window, "Choose the manager first.");
        Assert.Equal("Ama Owusu", window.Focused?.Name);
        window.Key(Keys.Down);
        Assert.Equal("Their PIN", window.Focused?.Name);
        window.Key(Keys.F5);
        See(window, "The manager types their PIN.");
        window.Settle();
        window.Type("0000");
        window.Key(Keys.Enter);
        See(window, "That is not Yaw Boateng's PIN.");
        window.Settle();
        window.Type("1357");
        window.Key(Keys.Enter);
        See(window, "Shift closed");
        window.Close();
        return app.Closing;
    }

    internal static async Task<TestTill> OfflineAsync(Database database, bool counted = false, bool closed = false)
    {
        var (shop, _) = await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        var till = await TestTill.EnrolAsync(box, database, shop);
        await till.Till.SyncOnceAsync();
        var cashier = await till.SignInAsync("Efua Mensah", "1234");
        await till.Till.Shifts.OpenAsync(cashier, 2_000 * Shopper.Domain.Money.Cedi);
        // Both have to have signed in here once to do it with the box away.
        await till.SignInAsync("Yaw Boateng", "1357");
        await box.KillAsync();
        if (counted)
            await till.Till.Shifts.CountAsync(cashier, NativeShiftCloseTests.Count((2_000_000, 5)));
        if (closed)
        {
            var count = NativeShiftCloseTests.Count((2_000_000, 9), (1_000_000, 1), (500_000, 1), (200_000, 2), (50_000, 1));
            await till.Till.Shifts.CountAsync(cashier, count);
            await till.Till.Shifts.CloseAsync(cashier);
            await till.Till.Shifts.OpenAsync(cashier, 1_000_000);
        }
        await till.LeaveAsync();
        return till;
    }
}
