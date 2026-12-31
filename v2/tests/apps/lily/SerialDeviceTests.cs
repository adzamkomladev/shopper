using System.Collections.Concurrent;
using Shopper.Desktop.Devices;
using Shopper.Desktop.Registers;
using Shopper.Domain;
using Shopper.Tests.Support;

namespace Shopper.Tests.Tills;

/// <summary>A scanner and a scale on real serial lines of this computer, with a simulator at the other end.</summary>
public sealed class SerialDeviceTests
{
    private static SerialDevice On(FakeSerial line) => new("serial", line.Path, 9_600);

    private static Task Soon(Func<bool> true_, string what) => Until.TrueAsync(() => Task.FromResult(true_()), () => what);

    [Fact]
    public async Task A_scanner_sends_whole_codes_and_comes_back_after_it_is_unplugged()
    {
        using var line = new FakeSerial();
        await using var desk = new DeviceDesk();
        var codes = new ConcurrentQueue<string>();
        desk.Scanned += codes.Enqueue;
        await desk.ApplyAsync(new RegisterSettings(Scanner: On(line)));
        await Soon(() => desk.Scanner == DeviceState.Connected, "The scanner did not connect.");

        line.Send("60340001");
        line.Send("20024\r\n6001240100011\r");
        await Soon(() => codes.Count == 2, "Two codes did not arrive.");
        Assert.Equal(["6034000120024", "6001240100011"], codes);

        // Half a code, then the cable goes: the next code must not be glued to it. Nor is a line of noise a code.
        line.Send("999");
        line.Unplug();
        await Soon(() => desk.Scanner == DeviceState.Lost, "Nobody noticed the cable.");
        line.PlugIn();
        await Soon(() => desk.Scanner == DeviceState.Connected, "The scanner did not come back.");
        line.Send(new string('7', 300) + "\r6034000120178\r");
        await Soon(() => codes.Count == 3, "The code after the cable did not arrive.");
        Assert.Equal("6034000120178", codes.Last());
    }

    [Fact]
    public async Task A_weight_counts_only_while_the_scale_says_it_is_steady_and_keeps_saying_so()
    {
        using var line = new FakeSerial();
        await using var desk = new DeviceDesk();
        await desk.ApplyAsync(new RegisterSettings(Scale: On(line)));
        await Soon(() => desk.Scale == DeviceState.Connected, "The scale did not connect.");
        Assert.Null(desk.Weight);

        line.Send("US,GS,+0001.100kg\r\n");
        await Soon(() => desk.Weight?.State == ScaleState.Moving, "The moving weight was not seen.");
        // Once could be a torn line that still looks like a weight.
        line.Send("ST,GS,+0001.234kg\r\n");
        await Task.Delay(100, TestContext.Current.CancellationToken);
        Assert.Equal(ScaleState.Moving, desk.Weight?.State);
        line.Send("ST,GS,+0001.234kg\r\n");
        await Soon(() => desk.Weight?.In("kg") == 1_234, "The steady weight was not seen.");

        // A scale that falls silent has no weight: the goods may be long gone.
        await Soon(() => desk.Weight is null, "An old weight was still offered.");
        line.Unplug();
        await Soon(() => desk.Scale == DeviceState.Lost, "Nobody noticed the cable.");
    }

    [Fact]
    public async Task Changing_the_settings_lets_go_of_the_old_port()
    {
        using var first = new FakeSerial();
        using var second = new FakeSerial();
        await using var desk = new DeviceDesk();
        var codes = new ConcurrentQueue<string>();
        desk.Scanned += codes.Enqueue;
        await desk.ApplyAsync(new RegisterSettings(Scanner: On(first)));
        await Soon(() => desk.Scanner == DeviceState.Connected, "The scanner did not connect.");
        await desk.ApplyAsync(new RegisterSettings(Scanner: On(second)));
        await Soon(() => desk.Scanner == DeviceState.Connected, "The second scanner did not connect.");
        first.Send("1111\r");
        second.Send("2222\r");
        await Soon(() => !codes.IsEmpty, "The second scanner was not heard.");
        await desk.ApplyAsync(new RegisterSettings());
        Assert.Equal(["2222"], codes);
        Assert.Equal((DeviceState.None, DeviceState.None), (desk.Scanner, desk.Scale));
    }

    [Fact]
    public async Task Two_devices_cannot_share_a_port_and_a_saved_set_up_survives_a_restart()
    {
        await using var database = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        await using var till = await TestTill.EnrolAsync(box, database, shop);
        var yaw = await till.ReadyAsync("Yaw Boateng", "1357");
        using var line = new FakeSerial();
        var fresh = await till.Till.Settings.ReadAsync();
        Assert.False(fresh.Value.CustomerScreen);

        var clash = fresh.Value with { Scanner = On(line), Scale = On(line) };
        Assert.Equal("SETTINGS_SCALE", await RefusedAsync(clash));
        Assert.Equal("SETTINGS_SCANNER", await RefusedAsync(fresh.Value with { Scanner = new("serial", "", 9_600) }));
        Assert.Equal("SETTINGS_SCALE", await RefusedAsync(fresh.Value with { Scale = new("serial", line.Path, 1) }));

        var wanted = fresh.Value with { Scale = On(line), CustomerScreen = true };
        await till.Till.Settings.SaveAsync(yaw, wanted, 0);
        await till.RestartAsync();
        Assert.Equal(wanted, (await till.Till.Settings.ReadAsync()).Value);
        await Soon(() => till.Till.Devices.Scale == DeviceState.Connected, "The till did not open its scale.");

        async Task<string> RefusedAsync(RegisterSettings next) =>
            (await Assert.ThrowsAsync<RuleException>(() => till.Till.Settings.SaveAsync(yaw, next, 0))).Code;
    }
}
