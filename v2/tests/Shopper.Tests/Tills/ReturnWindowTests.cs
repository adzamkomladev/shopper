using CushtyUI;
using Shopper.Desktop.Features;
using Shopper.Domain.Receipts;
using Shopper.Tests.Support;
using static Shopper.Tests.Tills.WindowTests;

namespace Shopper.Tests.Tills;

/// <summary>A return of another till's sale whose answer is lost, in the till's own window.</summary>
public sealed class ReturnWindowTests
{
    [Fact]
    public async Task An_unfinished_return_is_still_there_to_finish_after_leaving_it()
    {
        await using var database = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        await using var first = await TestTill.EnrolAsync(box, database, shop, "Till 2");
        await using var second = await TestTill.EnrolAsync(box, database, shop, "Till 3");
        var receipt = await SoldAsync(first);
        await first.Till.SyncOnceAsync();
        await second.ReadyAsync("Yaw Boateng", "1357");
        var folder = await second.LeaveAsync();
        // The window lives on one thread: nothing in here may await.
        await Task.Factory.StartNew(() => Walk(folder, receipt.Header.ReceiptNumber!, box), TaskCreationOptions.LongRunning);
        Assert.Equal("689000", await database.OneAsync("SELECT string_agg(total::text, ',') FROM refund"));
    }

    private static async Task<ReceiptDocument> SoldAsync(TestTill till)
    {
        var efua = await till.ReadyAsync();
        var basket = await till.Counter.ScanAsync(efua, "6034000120024");
        basket = await till.Counter.SetQuantityAsync(efua, basket.Quote.Lines[0].Draft.Id, 2_000);
        return (await till.Counter.PayAsync(efua, basket, TestTill.Cash(1_400_000))).Receipt!;
    }

    private static void Walk(string folder, string number, Box box)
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
        See(window, "Yaw Boateng Admin");
        window.Click("Yaw Boateng Admin");
        window.Type("1357");
        window.Key(Keys.Enter);
        See(window, "Ready for the next customer");
        window.Key(Keys.P, KeyModifiers.Alt);
        window.Settle();
        window.Type(number);
        window.Key(Keys.Enter);
        See(window, "Sold on another till");
        window.Key(Keys.E, KeyModifiers.Alt);
        See(window, "Refund 137.80");
        window.Type("Dented");
        // One of the two, typed and not entered: F5 takes what was typed, and refunds nothing yet.
        window.Click("2");
        window.Settle();
        window.Type("1");
        window.Key(Keys.F5);
        See(window, "Refund 68.90");
        var stopped = Task.Run(box.KillAsync);
        window.WaitFor(() => stopped.IsCompletedSuccessfully, 20, "the server to stop");
        window.Key(Keys.F5);
        See(window, "Ask the server again");
        NothingToTripOn(window);

        window.Key(Keys.Escape);
        See(window, "Finish the return");
        window.Key(Keys.E, KeyModifiers.Alt);
        See(window, "Ask the server again");
        var back = Task.Run(box.StartAsync);
        window.WaitFor(() => back.IsCompletedSuccessfully, 30, "the server to come back");
        window.Key(Keys.F5);
        See(window, "Give back in cash");
        NothingToTripOn(window);
    }
}
