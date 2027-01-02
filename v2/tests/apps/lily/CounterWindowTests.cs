using CushtyUI;
using Shopper.Desktop.Features;
using Shopper.Desktop.Sync;
using Shopper.Domain.Customers;
using Shopper.Tests.Support;
using static Shopper.Tests.Tills.WindowTests;

namespace Shopper.Tests.Tills;

/// <summary>Customers, sales on hold, part payments and returns in the till's own window, by keyboard.</summary>
public sealed class CounterWindowTests
{
    [Fact]
    public async Task A_sale_waits_for_a_purse_is_paid_two_ways_and_part_of_it_comes_back()
    {
        await using var database = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        await using var till = await TestTill.EnrolAsync(box, database, shop);
        var efua = await till.ReadyAsync();
        // Both names hold "esi". The one it starts a word of is the one meant.
        await till.Till.Customers.CreateAsync(efua, new("Kwesi Appiah", "0201234567", CustomerKinds.Individual, null, null));
        var folder = await till.LeaveAsync();
        // The window lives on one thread: nothing in here may await.
        await Task.Factory.StartNew(() => Walk(folder), TaskCreationOptions.LongRunning);

        Assert.Equal(
            "689000|credit:200000,cash:489000",
            await database.OneAsync(
                """
                SELECT s.total || '|' || string_agg(t.kind || ':' || t.amount, ',' ORDER BY t.kind DESC)
                FROM sale s JOIN sale_tender t ON t.sale_id = s.id GROUP BY s.id
                """
            )
        );
        Assert.Equal("Tin was dented", await database.OneAsync("SELECT reason FROM refund"));
        Assert.Equal("0", await database.OneAsync("SELECT sum(amount) FROM journal_line"));
    }

    private static void Walk(string folder)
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
        See(window, "Efua Mensah Cashier");
        window.Click("Efua Mensah Cashier");
        window.Type("1234");
        window.Key(Keys.Enter);

        See(window, "Ready for the next customer");
        window.Type("6034000120024");
        window.Key(Keys.Enter);
        See(window, "Remove Milo tin 400 g");
        // Three typed and not entered: F5 goes to the money with the new total in it.
        window.Key(Keys.F4);
        window.Settle();
        window.Type("3");
        window.Key(Keys.F5);
        See(window, "Charge 206.70");
        window.Key(Keys.F4);
        window.Settle();
        window.Type("1");
        window.Key(Keys.Enter);
        See(window, "Charge 68.90");
        window.Key(Keys.F5);
        window.Settle();
        window.Type("20");
        window.Key(Keys.F5);
        See(window, "Take off Cash 20.00");
        window.Settle();
        // Click the visible position without letting the driver scroll the payment into view.
        var remove = window.Find("Take off Cash 20.00", Role.Button).Bounds;
        Assert.True(remove.Height >= 44);
        var keypad = window.Find("Keypad", Role.Group).Bounds;
        Assert.True(remove.Right <= keypad.X || remove.Bottom <= keypad.Y, $"{remove} overlaps {keypad}");
        window.Click(remove.X + remove.Width / 2, remove.Y + remove.Height / 2);
        See(window, "Charge 68.90");
        Assert.Empty(window.FindAll("Take off Cash 20.00"));
        window.Key(Keys.F6);
        window.Settle();
        window.Type("Red cap");
        NothingToTripOn(window);
        window.Key(Keys.Enter);
        See(window, "Go on with Red cap");
        NothingToTripOn(window);
        window.Key(Keys.F7);
        window.Settle();
        window.Key(Keys.Enter);
        See(window, "Remove Milo tin 400 g");

        window.Key(Keys.U, KeyModifiers.Alt);
        window.Settle();
        window.Type("Nobody here");
        See(window, "Nobody matches “Nobody here”.");
        window.Key(Keys.Down);
        window.Key(Keys.Enter);
        See(window, "Add a customer");
        window.Key(Keys.Escape);
        window.Settle();
        window.Key(Keys.U, KeyModifiers.Alt);
        window.Settle();
        window.Type("esi");
        See(window, "Auntie Esi Chop Bar Esi Quaye 0244111222", Role.Option);
        NothingToTripOn(window);
        // Two people match: the first Enter points at one, the second takes them.
        window.Key(Keys.Enter);
        window.Settle();
        window.Key(Keys.Enter);
        See(window, "May spend 2,000.00 on account");
        window.Key(Keys.D5, KeyModifiers.Alt);
        window.Settle();
        window.Type("20");
        window.Key(Keys.F5);
        See(window, "Take off On account 20.00");
        NothingToTripOn(window);
        // The rest in cash, exactly.
        window.Key(Keys.F5);
        See(window, "Next customer");

        window.Key(Keys.P, KeyModifiers.Alt);
        See(window, "Choose a sale");
        window.Key(Keys.Enter);
        See(window, "Return goods", Role.Button);
        NothingToTripOn(window);
        window.Key(Keys.E, KeyModifiers.Alt);
        // What went on their account comes off it; only the rest leaves the drawer.
        See(window, "20.00 comes off what they owe");
        See(window, "Refund 48.90");
        window.Type("Tin was dented");
        NothingToTripOn(window);
        window.Key(Keys.F5);
        See(window, "Give back in cash");
        NothingToTripOn(window);
        window.WaitFor(
            () => app.Till!.Status is { Pending: 0, Blocked: 0, Server: ServerState.Online },
            20,
            "the sale and its refund to be sent"
        );
    }
}
