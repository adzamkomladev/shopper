using CushtyUI;
using Shopper.Desktop.Features;
using Shopper.Desktop.Sync;
using Shopper.Tests.Support;
using static Shopper.Tests.Tills.StockWindowTests;
using static Shopper.Tests.Tills.WindowTests;

namespace Shopper.Tests.Tills;

/// <summary>What a half-made count is protected from, and what the stock screen says without being opened again.</summary>
public sealed class StockDraftWindowTests
{
    private const string Milo = "6034000120024";

    [Fact]
    public async Task Recounting_keeps_the_pack_size_visible_on_a_small_till()
    {
        const string name = "Milo malt chocolate drink in a large family pack 400 g";
        await using var database = await Database.EmptyAsync();
        await using var till = await OfflineAsync(database, $"UPDATE product SET name = '{name}' WHERE sku = 'MILO-400'");
        await OnItsThread(till.Folder, "Yaw Boateng Admin", "1357", window =>
        {
            window.Key(Keys.D4, KeyModifiers.Ctrl);
            Pick(window, Milo, "Counted, each");
            window.Type("10");
            window.Key(Keys.Enter);
            See(window, $"Remove {name}");
            window.Key(Keys.D2, KeyModifiers.Alt);
            Pick(window, Milo, "Received, each");
            window.Type("3");
            window.Key(Keys.F5);
            See(window, "Delivery saved: 1 product");
            window.Key(Keys.D1, KeyModifiers.Alt);
            See(window, "Count again");
            NothingToTripOn(window);
            Assert.Contains(window.FindAll(name), line => line.Bounds.Height > 24);
        });
    }

    [Fact]
    public async Task Leaving_with_an_unsaved_count_asks_first_and_still_lets_the_person_go()
    {
        await using var database = await Database.EmptyAsync();
        await using var till = await OfflineAsync(database);
        await OnItsThread(till.Folder, "Yaw Boateng Admin", "1357", window =>
        {
            window.Key(Keys.D4, KeyModifiers.Ctrl);
            Pick(window, Milo, "Counted, each");
            window.Type("3");
            window.Key(Keys.Enter);
            See(window, "Remove Milo tin 400 g");
            window.Key(Keys.D2, KeyModifiers.Ctrl);
            window.Key(Keys.L, KeyModifiers.Ctrl | KeyModifiers.Shift);
            See(window, "Discard and sign out");
            NothingToTripOn(window);
            Assert.True(window.Find("Discard and sign out", Role.Button).Bounds.Height >= 44);
            Assert.True(window.Find("Cancel", Role.Button).Bounds.Height >= 44);
            window.Key(Keys.Escape);
            window.WaitFor(() => window.FindAll("Discard and sign out").Count == 0, 10, "the question to go");
            window.Key(Keys.D4, KeyModifiers.Ctrl);
            See(window, "Remove Milo tin 400 g");

            // Closing the window asks as well, and keeps the count.
            window.RequestClose();
            See(window, "Discard and close");
            NothingToTripOn(window);
            window.Click("Cancel");
            window.WaitFor(() => window.FindAll("Discard and close").Count == 0, 10, "the question to go");
            See(window, "Remove Milo tin 400 g");

            window.Key(Keys.L, KeyModifiers.Ctrl | KeyModifiers.Shift);
            See(window, "Discard and sign out");
            window.Click("Discard and sign out");
            See(window, "Yaw Boateng Admin");
            window.Click("Yaw Boateng Admin");
            window.Type("1357");
            window.Key(Keys.Enter);
            See(window, "Ready for the next customer");
            window.Key(Keys.D4, KeyModifiers.Ctrl);
            See(window, "Nothing counted yet");
            // Nothing to lose, nothing asked.
            window.Key(Keys.L, KeyModifiers.Ctrl | KeyModifiers.Shift);
            See(window, "Yaw Boateng Admin");
        });
    }

    [Fact]
    public async Task Closing_goes_ahead_once_the_unsaved_count_is_discarded()
    {
        await using var database = await Database.EmptyAsync();
        await using var till = await OfflineAsync(database);
        await OnItsThread(till.Folder, "Yaw Boateng Admin", "1357", window =>
        {
            window.Key(Keys.D4, KeyModifiers.Ctrl);
            Pick(window, Milo, "Counted, each");
            // Typed but not entered yet is still something to lose.
            window.Type("3");
            window.RequestClose();
            See(window, "Discard and close");
            Assert.False(window.QuitRequested);
            window.Click("Discard and close");
            window.WaitFor(() => window.QuitRequested, 10, "the till to close");
        });
    }

    [Fact]
    public async Task A_count_stops_at_the_most_lines_one_document_holds_and_can_still_be_saved()
    {
        await using var database = await Database.EmptyAsync();
        await using var till = await OfflineAsync(
            database,
            """
            INSERT INTO product SELECT (jsonb_populate_record(p, jsonb_build_object(
              'id', uuidv7(), 'sku', 'BULK' || n, 'name', 'Bulk ' || n))).* FROM product p, generate_series(1, 501) n
            WHERE p.sku = 'MILO-400'
            """
        );
        await OnItsThread(till.Folder, "Yaw Boateng Admin", "1357", window =>
        {
            window.Key(Keys.D4, KeyModifiers.Ctrl);
            for (var n = 1; n <= 500; n++)
            {
                Pick(window, $"BULK{n}", "Counted, each");
                window.Type("1");
                window.Key(Keys.Enter);
            }
            window.Type("BULK501");
            window.Key(Keys.Enter);
            See(window, "Save this count, then start another.");
            // A line already in it can still be put right.
            window.Key(Keys.A, KeyModifiers.Ctrl);
            Pick(window, "BULK500", "Counted, each");
            window.Type("2");
            window.Key(Keys.F5);
            See(window, "Count saved: 500 products");
        });
    }

    [Fact]
    public async Task An_open_list_of_records_says_when_a_refused_sale_starts_to_hold_them_up()
    {
        await using var database = await Database.EmptyAsync();
        await using var till = await OfflineAsync(database);
        await Task.Factory.StartNew(() => Refuse(till.Folder), TaskCreationOptions.LongRunning);
    }

    private static void Refuse(string folder)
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
        window.Type(Milo);
        window.Key(Keys.Enter);
        See(window, "Remove Milo tin 400 g");
        window.Key(Keys.F5);
        window.Settle();
        window.Type("70");
        window.Key(Keys.F5);
        See(window, "Next customer");
        window.Key(Keys.D4, KeyModifiers.Ctrl);
        Pick(window, Milo, "Counted, each");
        window.Type("3");
        window.Key(Keys.F5);
        See(window, "Count saved: 1 product");
        window.Key(Keys.D3, KeyModifiers.Alt);
        See(window, "Waiting to send");
        window.WaitFor(() => app.Till!.Status is { Pending: 2, Server: ServerState.Offline }, 20, "both to wait");
        var refused = app.Till!.Store.WriteAsync(db =>
            TestTill.Rows(db, "UPDATE outbox SET blocked_reason = 'TOTAL_MISMATCH: wrong' RETURNING id")
        );
        window.WaitFor(() => refused.IsCompletedSuccessfully, 10, "the refusal");
        app.Till.Nudge();
        See(window, "A refused sale (TOTAL_MISMATCH) is holding up stock uploads. Ask a manager to review it.");
    }

    /// <summary>A till whose box is gone and whose folder is free for a window. Disposing it deletes the folder.</summary>
    private static async Task<TestTill> OfflineAsync(Database database, string? seed = null)
    {
        var (shop, _) = await DemoRegister.CreateAsync(database);
        if (seed is not null)
            await database.RunAsync(seed);
        await using var box = await Box.StartAsync(database);
        var till = await TestTill.EnrolAsync(box, database, shop);
        await till.ReadyAsync("Yaw Boateng", "1357");
        await till.LeaveAsync();
        return till;
    }
}
