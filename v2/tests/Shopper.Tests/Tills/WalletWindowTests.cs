using CushtyUI;
using Shopper.Desktop.Features;
using Shopper.Tests.Support;
using static Shopper.Tests.Tills.WindowTests;

namespace Shopper.Tests.Tills;

public sealed class WalletWindowTests
{
    [Fact]
    public async Task Approval_does_not_finish_the_sale_under_a_quantity_edit()
    {
        using var provider = new FakePaystack();
        provider.Say("/charge", "pay_offline");
        provider.Say("/transaction/verify/", "ongoing");
        await using var database = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database, provider.Address);
        await using var till = await TestTill.EnrolAsync(box, database, shop);
        var efua = await till.ReadyAsync();
        var basket = await till.Counter.ScanAsync(efua, "6034000120024");
        await till.Counter.AskMomoAsync(efua, basket, 689_000, "0241234567", "mtn");
        var folder = await till.LeaveAsync();
        await Task.Factory.StartNew(() => Approve(folder, provider), TaskCreationOptions.LongRunning);
        Assert.Equal("0", await database.OneAsync("SELECT count(*) FROM sale"));
    }

    private static void Approve(string folder, FakePaystack provider)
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
        See(window, "Waiting for their approval");
        window.Key(Keys.F4);
        window.Settle();
        window.Type("2");
        provider.Say("/transaction/verify/", "success");
        window.WaitFor(() => window.FindAll("Approved").Count > 0 || window.FindAll("Next customer").Count > 0, 30, "approval");
        window.Settle();
        Assert.Empty(window.FindAll("Next customer"));
        window.Key(Keys.Enter);
        See(window, "Charge 68.90");
        NothingToTripOn(window);
    }
}
