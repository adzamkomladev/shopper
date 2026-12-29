using CushtyUI;
using Shopper.Desktop.Devices;
using Shopper.Desktop.Features;
using Shopper.Tests.Support;
using static Shopper.Tests.Tills.WindowTests;

namespace Shopper.Tests.Tills;

/// <summary>A manager connects a scanner, a scale and a customer screen, and a cashier sells with them.</summary>
public sealed class DevicesWindowTests
{
    [Fact]
    public async Task Scanned_and_weighed_goods_reach_the_basket_and_the_customer_sees_only_the_sale()
    {
        await using var database = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        await using var till = await TestTill.EnrolAsync(box, database, shop);
        await till.ReadyAsync("Yaw Boateng", "1357");
        var folder = await till.LeaveAsync();
        using var scanner = new FakeSerial();
        using var scale = new FakeSerial();
        await Task.Factory.StartNew(() => Walk(folder, scanner, scale), TaskCreationOptions.LongRunning).Unwrap();
    }

    private static Task Walk(string folder, FakeSerial scanner, FakeSerial scale)
    {
        using var fonts = FontLibrary.CreateDefault();
        CustomerPlace? monitor = new CustomerPlace(null);
        var app = new TillApp(folder, Path.Combine(folder, "no-older-till")) { FindMonitor = _ => monitor };
        var options = new HeadlessOptions
        {
            Width = 1024,
            Height = 700,
            Fonts = fonts,
        };
        using var window = new HeadlessHost(app, options);
        SignIn(window);
        Assert.Single(window.Windows);

        window.Key(Keys.T, KeyModifiers.Alt);
        See(window, "Scanner on a serial port");
        window.Click("Scanner on a serial port");
        window.Settle();
        window.Key(Keys.F5);
        See(window, "Enter the port, like /dev/ttyUSB0.");
        // The box that is wrong has the keyboard.
        window.Type(scanner.Path);
        window.Click("Scale on a serial port");
        window.Settle();
        window.Type(scale.Path);
        See(window, "Scale speed");
        See(window, "Scanner speed");
        window.Click("Show the sale on a second screen");
        NothingToTripOn(window);
        window.Key(Keys.F5);
        See(window, "Settings saved");
        window.WaitFor(() => window.Windows.Count == 2, 10, "the customer's window");
        var customer = window.Windows.Single(w => w != window);
        See(customer, "Welcome");
        var devices = app.Till!.Devices;
        window.WaitFor(
            () => (devices.Scanner, devices.Scale) == (DeviceState.Connected, DeviceState.Connected),
            10,
            "both devices"
        );
        // On another screen a code belongs to nothing, and is not kept for later.
        scanner.Send("6034000120178\r");
        See(window, "Open Checkout to scan");

        window.Key(Keys.D2, KeyModifiers.Ctrl);
        See(window, "Ready for the next customer");
        scanner.Send("6034000120024\r");
        See(window, "Remove Milo tin 400 g");
        See(customer, "Milo tin 400 g");
        Assert.Empty(window.FindAll("Remove Voltic water 500 ml"));

        window.Type("tomatoes");
        See(window, "Fresh tomatoes 28.00");
        window.Key(Keys.Enter);
        See(window, "Remove Fresh tomatoes");
        // Goods still moving on the scale cannot be charged for.
        scale.Weigh("US,GS,+0001.300kg");
        See(window, "Still moving");
        window.Settle();
        var scaleTop = window.Find("Scale", Role.Group).Bounds.Y;
        Assert.All(window.FindAll("Open Checkout to scan"), notice => Assert.True(notice.Bounds.Bottom + 16 <= scaleTop));
        window.Key(Keys.F9);
        See(window, "Wait until the weight is steady.");
        window.WaitFor(
            () =>
            {
                scale.Weigh("ST,GS,+0001.234kg");
                return window.FindAll("Use weight · F9").Count > 0 && devices.Weight?.In("kg") == 1_234;
            },
            10,
            "the steady weight"
        );
        NothingToTripOn(window);
        scale.Weigh("ST,GS,+0001.234kg");
        window.Key(Keys.F9);
        See(customer, "1.234 kg");
        NothingToTripOn(customer);

        window.Key(Keys.F5);
        window.Settle();
        window.Key(Keys.Enter);
        See(window, "Next customer");
        See(customer, "Thank you");
        // Locking the till leaves nothing of the sale for the next person to read.
        window.Key(Keys.L, KeyModifiers.Ctrl | KeyModifiers.Shift);
        See(window, "Yaw Boateng Admin");
        See(customer, "Welcome");
        Assert.Empty(customer.FindAll("Thank you"));

        customer.Window.Close();
        window.WaitFor(() => window.Windows.Count == 1, 5, "the second window to close");
        app.LookForMonitor();
        window.WaitFor(() => window.Windows.Count == 2, 5, "a closed customer window to reopen");
        See(window.Windows.Single(w => w != window), "Welcome");

        // The monitor is unplugged: its window must not land on top of the till, and comes back with it.
        monitor = null;
        app.LookForMonitor();
        window.WaitFor(() => window.Windows.Count == 1, 10, "the customer's window to close");
        monitor = new CustomerPlace(null);
        app.LookForMonitor();
        window.WaitFor(() => window.Windows.Count == 2, 10, "the customer's window to return");
        window.Close();
        Assert.DoesNotContain(window.Windows, w => w != window);
        return app.Closing;
    }

    private static void SignIn(HeadlessHost window)
    {
        See(window, "Yaw Boateng Admin");
        window.Click("Yaw Boateng Admin");
        window.Type("1357");
        window.Key(Keys.Enter);
        See(window, "Ready for the next customer");
    }
}
