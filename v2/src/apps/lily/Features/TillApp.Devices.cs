using CushtyUI.Platform;
using Shopper.Desktop.Devices;

namespace Shopper.Desktop.Features;

/// <summary>What is plugged into the till: codes from the scanner, the scale's weight, and the customer's window.</summary>
public sealed partial class TillApp
{
    private static readonly TimeSpan BetweenLooks = TimeSpan.FromSeconds(3);
    private CustomerWindow? _customer;
    private AppWindow? _customerWindow;
    private CustomerPlace? _place;
    private bool _customerWanted;
    private Timer? _looking;

    /// <summary>Where the customer's window can go, or null when there is no monitor for it. A test has its own.</summary>
    internal Func<AppWindow, CustomerPlace?> FindMonitor { get; init; } = Desktop.Devices.Monitors.BesideTill;

    private void UseDevices(Till till)
    {
        till.Devices.Changed += () => Post(DevicesCommand);
        till.Devices.Scanned += code => Post(ScannedCommand(code));
        // Nothing tells the till that a monitor came or went.
        _looking = new Timer(
            _ =>
            {
                if (till.Devices.CustomerScreen)
                    Post(MonitorsCommand);
            },
            null,
            BetweenLooks,
            BetweenLooks
        );
    }

    [Command]
    private void Devices()
    {
        _counter?.DevicesChanged();
        var wanted = _till?.Devices.CustomerScreen == true;
        if (wanted == _customerWanted)
            return;
        _customerWanted = wanted;
        LookForMonitor();
        if (wanted && _place is null)
            _toasts.Show("No second screen is connected. The sale shows there once one is.", NoticeKind.Warning);
    }

    [Command]
    private void Monitors() => LookForMonitor();

    /// <summary>
    /// Opens, moves or closes the customer's window as monitors come and go. Without a monitor of its own it would land on
    /// top of the till, so then there is none.
    /// </summary>
    internal void LookForMonitor()
    {
        var place = _till?.Devices.CustomerScreen == true ? FindMonitor(Window) : null;
        if (place == _place && _customerWindow is not { IsOpen: false })
            return;
        CloseCustomer();
        _place = place;
        if (place is null)
            return;
        _customer = new CustomerWindow(_till!.Register.BranchName);
        _customerWindow = OpenWindow(
            _customer,
            new WindowOptions
            {
                Title = "Shopper for the customer",
                Width = place.Bounds?.Width ?? 1024,
                Height = place.Bounds?.Height ?? 768,
                X = place.Bounds?.X,
                Y = place.Bounds?.Y,
                State = place.Bounds is null ? WindowState.Normal : WindowState.FullScreen,
            }
        );
        // The keyboard and the wedge scanner stay with the till.
        Window.Raise();
        _counter?.Face();
    }

    private void CloseCustomer()
    {
        if (_customerWindow is { IsOpen: true } open)
            open.Close();
        (_customer, _customerWindow, _place) = (null, null, null);
    }

    /// <summary>A till nobody is signed in to shows the customer nothing. A window somebody closed comes back here.</summary>
    private void ClearCustomer()
    {
        if (_customerWindow is { IsOpen: true })
            _customer?.Show(CustomerView.Welcome);
        if (_till is not null)
            _ = CustomerView.Welcome.ShowAsync(_till.Devices);
        LookForMonitor();
    }

    [Command]
    private void Scanned(string code)
    {
        // Before anyone has signed in there is no basket for it.
        if (_cashier is null || _counter is not { } counter)
            return;
        if (_help || _status)
            _toasts.Show("Close the dialog to scan", NoticeKind.Warning);
        else if (_at != Screen.Checkout)
            _toasts.Show("Open Checkout to scan", NoticeKind.Warning);
        else if (!counter.Scanned(code))
            _toasts.Show("Finish this first, then scan again", NoticeKind.Warning);
    }
}
