using CushtyUI;
using Shopper.Desktop.Features;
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
        var receipt = (await first.SellAsync(await first.ReadyAsync(), "6034000120024", 700_000)).Receipt!;
        await first.Till.SyncOnceAsync();
        await second.ReadyAsync("Yaw Boateng", "1357");
        var folder = await second.LeaveAsync();
        // The window lives on one thread: nothing in here may await.
        await Task.Factory.StartNew(() => Walk(folder, receipt.Header.ReceiptNumber!, box), TaskCreationOptions.LongRunning);
        Assert.Equal("1", await database.OneAsync("SELECT count(*) FROM refund"));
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
        See(window, "Refund 68.90");
        window.Type("Dented");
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
