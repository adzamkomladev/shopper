using CushtyUI;
using Shopper.Desktop.Features;
using Shopper.Tests.Support;
using static Shopper.Tests.Tills.WindowTests;

namespace Shopper.Tests.Tills;

/// <summary>Counting the shelf and taking in a delivery from the keyboard, in the smallest window the till supports.</summary>
public sealed class StockWindowTests
{
    private const string Milo = "6034000120024";

    [Fact]
    public async Task A_count_and_a_delivery_are_typed_offline_and_reach_the_books_when_the_box_returns()
    {
        await using var database = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        await using var till = await TestTill.EnrolAsync(box, database, shop);
        await till.ReadyAsync("Yaw Boateng", "1357");
        var folder = await till.LeaveAsync();
        await box.KillAsync();
        await OnItsThread(folder, "Yaw Boateng Admin", "1357", CountAndReceive);

        await box.StartAsync();
        var again = await TestTill.OpenAsync(folder);
        await again.Till.SyncOnceAsync();
        await again.LeaveAsync();
        Assert.Equal(
            ["count|MILO-400|5000", "count|TOMATO|2500", "receipt|MILO-400|12000", "sale|MILO-400|-1000"],
            await database.RowsAsync(
                """
                SELECT concat_ws('|', m.reason, p.sku, m.quantity_thousandths) FROM stock_movement m
                JOIN product p ON p.id = m.product_id ORDER BY 1
                """
            )
        );
        Assert.Equal(
            "Auntie Esi|INV-7",
            await database.OneAsync(
                "SELECT concat_ws('|', payload->>'supplier', payload->>'reference') FROM stock_document WHERE kind = 'receipt'"
            )
        );
    }

    [Fact]
    public async Task A_cashier_without_the_permission_has_no_stock_screen_by_tab_or_key()
    {
        await using var database = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        await using var till = await TestTill.EnrolAsync(box, database, shop);
        await till.ReadyAsync();
        var folder = await till.LeaveAsync();
        await OnItsThread(folder, "Efua Mensah Cashier", "1234", window =>
        {
            Assert.Empty(window.FindAll("Stock", Role.Tab));
            window.Key(Keys.D4, KeyModifiers.Ctrl);
            window.Settle();
            See(window, "Ready for the next customer");
            Assert.Empty(window.FindAll("Count"));
        });
    }

    [Fact]
    public async Task Someone_who_may_only_read_stock_sees_what_was_refused_and_skipped_but_no_forms()
    {
        await using var database = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(database);
        await database.GrantAsync("stock.read");
        await using var box = await Box.StartAsync(database);
        await using var till = await TestTill.EnrolAsync(box, database, shop);
        var manager = await till.ReadyAsync("Yaw Boateng", "1357");
        await till.SignInAsync("Efua Mensah", "1234");
        await box.KillAsync();
        var milo = Guid.Parse(await database.OneAsync("SELECT id FROM product WHERE sku = 'MILO-400'"));
        var skipped = await till.Till.Stock.CountAsync(manager, [(milo, 4_000)]);
        var refused = await till.Till.Stock.ReceiveAsync(manager, [(milo, 2_500)]);
        await till.Till.Store.WriteAsync(db =>
        {
            TestTill.Rows(
                db,
                $$"""
                UPDATE stock_document SET accepted_at = created_at, result = '{"skippedProductIds":["{{milo}}"]}'
                WHERE id = '{{skipped}}'
                """
            );
            return TestTill.Rows(
                db,
                $"UPDATE stock_document SET blocked_code = 'INVALID', blocked_reason = 'Enter it again.' WHERE id = '{refused}'"
            );
        });
        var folder = await till.LeaveAsync();
        await OnItsThread(folder, "Efua Mensah Cashier", "1234", window =>
        {
            window.Key(Keys.D4, KeyModifiers.Ctrl);
            See(window, "Check items");
            See(window, "Review these items skipped after the restore because a newer count exists. MILO-400");
            See(window, "Refused");
            See(window, "Enter it again.");
            See(window, "Milo tin 400 g × 2.5");
            See(window, "Your role can see stock records. A manager can count and receive goods.");
            Assert.Empty(window.FindAll("Count"));
            window.Key(Keys.F5);
            NothingToTripOn(window);
        });
    }

    private static void CountAndReceive(HeadlessHost window)
    {
        window.Type(Milo);
        window.Key(Keys.Enter);
        See(window, "Remove Milo tin 400 g");

        window.Key(Keys.D4, KeyModifiers.Ctrl);
        See(window, "Nothing counted yet");
        NothingToTripOn(window);
        window.Key(Keys.F5);
        See(window, "Add a product first.");
        window.Type("no such thing");
        window.Key(Keys.Enter);
        See(window, "No product matches");
        NothingToTripOn(window);

        Pick(window, Milo, "Counted, each");
        window.Type(Milo);
        window.Key(Keys.Enter);
        See(window, "Type a quantity, for example 3 or 0.75. Was that a barcode?");
        NothingToTripOn(window);
        window.Key(Keys.A, KeyModifiers.Ctrl);
        window.Type("3");
        window.Key(Keys.Enter);
        See(window, "Remove Milo tin 400 g");
        Pick(window, "TOMATO", "Counted, kg");
        window.Type("2.5");
        window.Key(Keys.Enter);
        See(window, "Remove Fresh tomatoes");
        Pick(window, Milo, "Counted, each");
        window.Type("5");
        window.Key(Keys.Enter);
        window.WaitFor(() => window.FindAll("5 each").Count == 1, 10, "the corrected count");
        NothingToTripOn(window);

        // The half-made count waits while a customer buys a tin that was already counted.
        window.Key(Keys.D2, KeyModifiers.Ctrl);
        See(window, "Quantity of Milo tin 400 g");
        window.Key(Keys.F5);
        window.Settle();
        window.Type("70");
        window.Key(Keys.F5);
        See(window, "Next customer");
        window.Key(Keys.D4, KeyModifiers.Ctrl);
        See(window, "Count again");
        window.Key(Keys.F5);
        See(window, "Milo tin 400 g was sold after you counted it. Count it again.");
        NothingToTripOn(window);
        // The old figure is not offered: Enter alone must not pass it off as a new count.
        Pick(window, Milo, "Counted, each");
        window.Key(Keys.Enter);
        See(window, "Type a quantity, for example 3 or 0.75. Was that a barcode?");
        window.Type("4");
        window.Key(Keys.Enter);
        window.WaitFor(() => window.FindAll("4 each").Count == 1, 10, "the new count");
        window.Key(Keys.F5);
        See(window, "Count saved: 2 products");
        See(window, "Nothing counted yet");

        window.Key(Keys.D2, KeyModifiers.Alt);
        See(window, "Nothing received yet");
        Pick(window, Milo, "Received, each");
        window.Type("0");
        window.Key(Keys.F5);
        See(window, "Type how much arrived.");
        window.Key(Keys.A, KeyModifiers.Ctrl);
        window.Type("12");
        window.Focus("Supplier (optional)");
        window.Type("Auntie Esi");
        window.Focus("Invoice (optional)");
        window.Type("INV-7");
        NothingToTripOn(window);
        window.Key(Keys.F5);
        See(window, "Delivery saved: 1 product");

        window.Key(Keys.D3, KeyModifiers.Alt);
        window.WaitFor(() => window.FindAll("Waiting to send").Count == 2, 10, "both documents in the queue");
        See(window, "Milo tin 400 g × 4, Fresh tomatoes × 2.5");
        NothingToTripOn(window);
    }

    internal static void Pick(HeadlessHost window, string code, string box)
    {
        window.Type(code);
        window.Key(Keys.Enter);
        window.WaitFor(() => window.Focused?.Name == box, 10, box);
    }
}
