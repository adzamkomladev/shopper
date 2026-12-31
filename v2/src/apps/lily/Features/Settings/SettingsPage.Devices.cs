using Shopper.Desktop.Registers;

namespace Shopper.Desktop.Features.Settings;

/// <summary>The scanner, the scale and the customer's screen.</summary>
public sealed partial class SettingsPage
{
    /// <summary>A serial port on screen: whether it is used, which one, and how fast.</summary>
    private sealed class PortBox
    {
        public ComboState Path { get; } = new();
        public SelectState Speed { get; } = new();
        public bool Used { get; set; }

        public SerialDevice? Chosen => Used ? new("serial", Path.Editor.Value.Trim(), SettingsDesk.Speeds[Speed.Selected]) : null;

        public void Fill(SerialDevice? saved)
        {
            Used = saved is not null;
            Path.Editor.SetText(saved?.Path ?? "");
            Speed.Selected = Math.Max(0, Array.IndexOf(SettingsDesk.Speeds, saved?.BaudRate ?? 9_600));
        }
    }

    private readonly PortBox _scanner = new();
    private readonly PortBox _scale = new();
    private readonly PortBox _display = new();
    private bool _customerScreen;

    private void FillDevices(RegisterSettings value)
    {
        _scanner.Fill(value.Scanner);
        _scale.Fill(value.Scale);
        _display.Fill(value.Display);
        _customerScreen = value.CustomerScreen;
    }

    private void Plugged()
    {
        Text("A scanner that types like a keyboard needs nothing here.").Small().Muted().Wrap();
        Switch("Scanner on a serial port", _scanner.Used, UseScannerCommand).MinHeight(44).ItemsCenter();
        if (_scanner.Used)
            Port(_scanner, "scanner", "Scanner’s port", "Scanner speed", "SETTINGS_SCANNER");
        Switch("Scale on a serial port", _scale.Used, UseScaleCommand).MinHeight(44).ItemsCenter();
        if (_scale.Used)
        {
            Port(_scale, "scale", "Scale’s port", "Scale speed", "SETTINGS_SCALE");
            Text("Set the scale to send its weight all the time, like ST,GS,+0001.234kg.").Small().Muted().Wrap();
        }
        Switch("Pole display on a serial port", _display.Used, UseDisplayCommand).MinHeight(44).ItemsCenter();
        if (_display.Used)
            Port(_display, "display", "Display’s port", "Display speed", "SETTINGS_DISPLAY");
        Switch("Show the sale on a second screen", _customerScreen, ShowCustomerCommand).MinHeight(44).ItemsCenter();
        if (_customerScreen)
            Text("The customer sees the goods and the total, and nothing else.").Small().Muted().Wrap();
    }

    private void Port(PortBox box, string id, string label, string speed, string code)
    {
        using (Row(id: code).Gap(12).ItemsStart())
        {
            using (Field(label, At(code)).Share())
                Choice(box.Path, _ports, id, SettingsDesk.PortExample);
            using (Field(speed, id: "speed").Width(168))
                Select(box.Speed, Speeds, PickedCommand).FillWidth().MinHeight(48);
        }
    }

    [Command]
    private void UseScanner() => Use(_scanner, "scanner");

    [Command]
    private void UseScale() => Use(_scale, "scale");

    [Command]
    private void UseDisplay() => Use(_display, "display");

    private void Use(PortBox box, string id)
    {
        (box.Used, Problem) = (!box.Used, null);
        if (box.Used)
            Focus(id);
    }

    [Command]
    private void ShowCustomer() => _customerScreen = !_customerScreen;
}
