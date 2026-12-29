using System.Globalization;
using Shopper.Desktop.Printing;
using Shopper.Desktop.Registers;

namespace Shopper.Desktop.Features.Settings;

/// <summary>Which printer, how it is reached, and whether it answers.</summary>
public sealed partial class SettingsPage
{
    private static readonly (string Kind, string Name)[] Ways =
    [
        ("network", "Network"),
        ("usb", "USB"),
        ("serial", "Serial port"),
    ];
    private static readonly SelectOption[] Speeds =
    [
        .. SettingsDesk.Speeds.Select(s => new SelectOption(s.ToString(CultureInfo.InvariantCulture))),
    ];

    private readonly TextEditor _host = new() { MaxLength = 253 };
    private readonly TextEditor _port = new() { MaxLength = 5, Filter = TextFilter.Number };
    private readonly ComboState _usb = new();
    private readonly ComboState _path = new();
    private readonly SelectState _speed = new();
    private IReadOnlyList<string> _printers = [];
    private IReadOnlyList<string> _ports = [];
    private string? _model;
    private string _way = "network";
    private bool _automatic;
    private int _paperMm;

    private Printer? Chosen =>
        _model is null
            ? null
            : new(
                _model,
                _way switch
                {
                    "network" => new(_way, _host.Value.Trim(), int.TryParse(_port.Value, out var port) ? port : 0),
                    "usb" => new(_way, PrinterName: _usb.Editor.Value.Trim()),
                    _ => new(_way, Path: _path.Editor.Value.Trim(), BaudRate: SettingsDesk.Speeds[_speed.Selected]),
                }
            );

    /// <summary>Why the printer did not answer, said beside the address it was tried at.</summary>
    private string? Unreached => ProblemCode?.StartsWith("PRINTER_", StringComparison.Ordinal) == true ? Problem : null;

    private void FillPrinter(RegisterSettings value)
    {
        var to = value.Printer?.Connection;
        (_model, _way, _automatic, _paperMm) = (
            value.Printer?.Model,
            to?.Kind ?? "network",
            value.PrintAutomatically,
            value.PaperMm
        );
        _host.SetText(to?.Host ?? "");
        _port.SetText((to?.Port ?? 9100).ToString(CultureInfo.InvariantCulture));
        _usb.Editor.SetText(to?.PrinterName ?? "");
        _path.Editor.SetText(to?.Path ?? "");
        _speed.Selected = Math.Max(0, Array.IndexOf(SettingsDesk.Speeds, to?.BaudRate ?? 9_600));
    }

    private async Task FindAsync() => (_printers, _ports) = await PrintDesk.FindAsync();

    private void Printing()
    {
        using (Field("Printer", hint: _model is null ? "Receipts are kept on this till and not printed." : null, id: "model"))
        using (Segmented(label: "Printer").FillWidth().Fill(Colors.Background).Border(1, Colors.Border))
        {
            Outlined(Segment("None", _model is null, ModelCommand(null)), _model is null);
            foreach (var model in PrinterModel.All)
                Outlined(
                    Segment(model.Label, _model == model.Name, ModelCommand(model.Name), id: model.Name),
                    _model == model.Name
                );
        }
        if (_model is null)
            return;
        using (Field("How it is connected", id: "way"))
        using (Segmented(label: "How it is connected").FillWidth().Fill(Colors.Background).Border(1, Colors.Border))
            foreach (var (kind, name) in Ways)
                Outlined(Segment(name, _way == kind, WayCommand(kind), id: name), _way == kind);
        Where();
        if (Unreached is { } problem)
            Banner(NoticeKind.Error, problem, id: "unreached");
        using (Field("Paper", id: "paper"))
        using (Segmented(label: "Paper").FillWidth().Fill(Colors.Background).Border(1, Colors.Border))
            foreach (var width in (int[])[80, 58])
                Outlined(Segment($"{width} mm", _paperMm == width, PaperCommand(width), id: width), _paperMm == width);
        Switch("Print after every sale", _automatic, AutomaticCommand).MinHeight(44).ItemsCenter();
        using (Row().Gap(8).WrapItems())
        {
            Button("Print a test page", TestCommand).MinHeight(48).Disabled(Busy);
            Button("Open the drawer", DrawerCommand).MinHeight(48).Disabled(Busy);
        }
    }

    private void Where()
    {
        if (_way == "network")
            using (Row().Gap(12).ItemsStart())
            {
                using (Field("Address", At("SETTINGS_HOST"), "The printer’s own test slip shows it", id: "host").Share())
                    Entry(_host, "host", "192.168.1.50").OnKey(Keys.Enter, SaveCommand);
                using (Field("Port", At("SETTINGS_PORT"), id: "port").Width(110))
                    Entry(_port, "port", "9100").OnKey(Keys.Enter, SaveCommand);
            }
        else if (_way == "usb")
            using (Field("Printer’s name", At("SETTINGS_NAME"), "As Windows lists it"))
                Choice(_usb, _printers, "usb", "POS-80");
        else
            using (Row().Gap(12).ItemsStart())
            {
                using (Field("Port", At("SETTINGS_PATH")).Share())
                    Choice(_path, _ports, "path", SettingsDesk.PortExample);
                using (Field("Printer speed", id: "speed").Width(168))
                    Select(_speed, Speeds, PickedCommand).FillWidth().MinHeight(48);
            }
    }

    /// <summary>What this computer knows, to pick from, or anything else typed in.</summary>
    private void Choice(ComboState state, IReadOnlyList<string> known, string id, string example)
    {
        var box = ComboBox(state, known, PickedCommand, example, id: id)
            .FillWidth()
            .MinHeight(48)
            .FontSize(18)
            .OnFocusChange(FocusMovedCommand);
        if (FocusIsIn(id))
            box.Border(2, Colors.Accent);
    }

    [Command]
    private void Model(string? model)
    {
        (_model, Problem) = (model, null);
        if (model is not null && _way == "network" && _host.Length == 0)
            Focus("host");
    }

    [Command]
    private void Way(string way)
    {
        (_way, Problem) = (way, null);
        ToWhere();
    }

    private void ToWhere() =>
        Focus(
            _way switch
            {
                "network" => "host",
                "usb" => "usb",
                _ => "path",
            }
        );

    [Command]
    private void Paper(int width) => _paperMm = width;

    [Command]
    private void Automatic() => _automatic = !_automatic;

    [Command]
    private void Picked() { }

    /// <summary>Uses what is on screen, saved or not: a printer is tried first and kept when it works.</summary>
    [Command]
    private void Test() =>
        TryOut(printer => till.Printing.TestAsync(cashier, printer, _paperMm), "Sent a test page to the printer");

    [Command]
    private void Drawer() => TryOut(printer => till.Printing.OpenDrawerAsync(cashier, printer), "Told the drawer to open");

    private async void TryOut(Func<Printer, Task> attempt, string done)
    {
        if (Chosen is not { } printer)
            return;
        if (await OnceAsync(() => attempt(printer)))
            say(done);
        else
            GoToProblem();
        Invalidate();
    }
}
