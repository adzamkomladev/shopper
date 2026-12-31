using Shopper.Desktop.Devices;
using Shopper.Desktop.Features;
using Shopper.Desktop.Registers;
using Shopper.Tests.Support;

namespace Shopper.Tests.Tills;

public sealed class PoleDisplayTests
{
    [Fact]
    public async Task The_serial_pole_displays_only_the_last_item_and_total_then_change_and_recovers_after_disconnect()
    {
        using var cable = new FakeSerial();
        await using var devices = new DeviceDesk();
        await devices.ApplyAsync(new RegisterSettings(Display: new SerialDevice("serial", cable.Path, 9600)));
        var sale = new CustomerView([new(Guid.CreateVersion7(), "Milo\u001b@\f 400g", "1", 689_000)], 689_000);
        await sale.ShowAsync(devices);
        Assert.Equal(DeviceState.Connected, devices.Display.State);
        Assert.Equal("9600", await cable.SpeedAsync());
        var frame = cable.Frame();
        Assert.Equal("\u001b@\f\u001f$\u0001\u0001", frame[..7]);
        Assert.StartsWith("Milo", frame[7..]);
        Assert.DoesNotContain('\u001b', frame[7..]);
        Assert.DoesNotContain('\f', frame[7..]);
        Assert.Equal("\u001f$\u0001\u0002Total GHS 68.90     ", frame[27..]);

        await devices.ApplyAsync(
            new RegisterSettings(Display: new SerialDevice("serial", cable.Path, 9600), CustomerScreen: true)
        );
        Assert.Equal(DeviceState.Connected, devices.Display.State);
        cable.Unplug();
        await sale.ShowAsync(devices);
        Assert.Equal(DeviceState.Lost, devices.Display.State);
        cable.PlugIn();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (devices.Display.State != DeviceState.Connected)
            await Task.Delay(50, timeout.Token);
        Assert.Equal(frame, cable.Frame());
        await new CustomerView([], 689_000, 11_000, true).ShowAsync(devices);
        Assert.Equal(DeviceState.Connected, devices.Display.State);
        Assert.Equal(("Change GHS 1.10", "Thank you"), cable.Rows());
        Assert.Equal("9600", await cable.SpeedAsync());
        await new CustomerView([], 689_000, 0).ShowAsync(devices);
        Assert.Equal(("Thank you", ""), cable.Rows());
        await CustomerView.Welcome.ShowAsync(devices);
        Assert.Equal(("Welcome", ""), cable.Rows());
    }

    [Fact]
    public async Task A_scale_and_second_monitor_survive_restart_without_breaking_v1s_strict_settings_shape()
    {
        await using var db = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(db);
        await using var box = await Box.StartAsync(db);
        await using var till = await TestTill.EnrolAsync(box, db, shop);
        var manager = await till.ReadyAsync("Yaw Boateng", "1357");
        using var pole = new FakeSerial();
        using var scale = new FakeSerial();
        var first = await till.Till.Settings.ReadAsync();
        var next = first.Value with
        {
            Scale = new("serial", scale.Path, 9600),
            Display = new("serial", pole.Path, 9600),
            CustomerScreen = true,
        };
        await till.Till.Settings.SaveAsync(manager, next, first.Revision);
        Assert.Equal("serial", await till.OneAsync("SELECT json_extract(payload,'$.display.kind') FROM till_setting"));
        Assert.Equal(
            "0",
            await till.OneAsync(
                """
                SELECT count(*) FROM till_setting, json_each(till_setting.payload) WHERE key IN ('scale','customerScreen')
                """
            )
        );
        await till.RestartAsync();
        Assert.Equal(next, (await till.Till.Settings.ReadAsync()).Value);
        Assert.True(till.Till.Devices.CustomerScreen);
        await CustomerView.Welcome.ShowAsync(till.Till.Devices);
        Assert.Equal(("Welcome", ""), pole.Rows());
    }
}
