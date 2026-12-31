using Shopper.Desktop.Devices;
using Shopper.Desktop.Features.Drawer;
using Shopper.Desktop.Features.Management;
using Shopper.Desktop.Features.Prices;
using Shopper.Desktop.Features.Sales;
using Shopper.Desktop.Features.Selling;
using Shopper.Desktop.Features.Settings;
using Shopper.Desktop.Features.Start;
using Shopper.Desktop.Features.Stock;
using Shopper.Desktop.Registers;
using Shopper.Desktop.Selling;
using Shopper.Desktop.Storage;

namespace Shopper.Desktop.Features;

/// <summary>The window: from an empty computer, to a till, to a person, to a shift, to selling.</summary>
public sealed partial class TillApp : App
{
    private readonly string _folder;
    private readonly string _olderFolder;
    private readonly ToastState _toasts = new();
    private RegisterHome? _home;
    private Till? _till;
    private Cashier? _cashier;
    private View? _start;
    private CounterPage? _counter;
    private PricesPage? _prices;
    private SalesPage? _sales;
    private SettingsPage? _settings;
    private StockPage? _stock;
    private Screen _at;
    private Leaving? _leaving;
    private bool _discarded;
    private string? _stopped;

    public TillApp(string folder, string olderFolder)
    {
        (_folder, _olderFolder) = (folder, olderFolder);
        Theme = Look.Theme;
    }

    /// <summary>The open till, for a test that looks behind the window.</summary>
    internal Till? Till => _till;

    protected override async void Started(UiContext ui)
    {
        try
        {
            _home = await Task.Run(() => RegisterHome.Take(_folder));
            if (_home is not { } home)
            {
                _stopped = "Shopper is already open on this computer. Use that window.";
                return;
            }
            await Task.Run(() => OlderTill.MoveIn(home, _olderFolder));
            if (home.Read() is { } register)
                await OpenAsync(register);
            else
                _start = new EnrolPage(home, Joined, AskForPassword);
        }
        catch (LocalStoreException broken)
        {
            _stopped = broken.Message;
        }
    }

    internal Task Closing { get; private set; } = Task.CompletedTask;

    public override void OnClosed(UiContext ui)
    {
        _looking?.Dispose();
        CloseCustomer();
        // Everything sold is already on disk. This only lets go of the file and the connection.
        // Closing stops the window dispatcher. Shutdown continuations must finish without it.
        Closing = Task.Run(CloseAsync);
        base.OnClosed(ui);
    }

    protected override void Render()
    {
        if (_stopped is { } why)
            Stopped(why);
        else if (ManagingAlone)
            ManagementAlone();
        else if (_door is { } door)
            Place(door);
        else if (_cashier is not null && _counter is not null)
            Working();
        else if (_start is { } page)
            Place(page);
        else
            using (Content("Shopper").ItemsCenter().Justify(Justify.Center))
                Spinner(label: "Opening this till").Size(28);
        AskToDiscard();
        // Keep notices clear of the payment controls on the right and the scale reading above the basket footer.
        var weighing = _at == Screen.Checkout && _counter is not null && _till!.Devices.Scale != DeviceState.None;
        Toasts(_toasts, ToastedCommand).Pin(Align.Start, Align.End, 24, weighing ? -132 : -72);
    }

    private void Stopped(string why)
    {
        using (Content("Shopper").Pad(48).Gap(12).ItemsCenter().Justify(Justify.Center))
        {
            Text("This till did not open").Title().Bold();
            Text(why).Muted().Wrap().MaxWidth(520).TextAlign(TextAlign.Center);
        }
    }

    private async void Joined(RegisterFile register)
    {
        await OpenAsync(register);
        Invalidate();
    }

    private async Task OpenAsync(RegisterFile register)
    {
        _till = await Till.OpenAsync(_home!, register);
        _till.Changed += () => Post(SyncedCommand);
        _till.Printing.Changed += () => Post(PrintedCommand);
        UseDevices(_till);
        _till.Connect();
        Devices();
        AskWho();
    }

    private void AskWho()
    {
        (_status, _help) = (false, false);
        (_stock, _drawer, _leaving, _management, _beforeShift) = (null, null, null, null, false);
        (_cashier, _counter, _prices, _sales, _settings, _at) = (null, null, null, null, null, Screen.Checkout);
        ClearCustomer();
        var page = new SignInPage(_till!, SignedIn, AskForPassword);
        _start = page;
        page.Open();
    }

    private async void SignedIn(Cashier cashier)
    {
        _cashier = cashier;
        if (MayManage)
            _management = new ManagementPage(_till!.Client, cashier.Session.Token, _till.Nudge);
        var shift = await _till!.Shifts.CurrentAsync();
        if (shift is null)
            OpenNext();
        else
            StartSelling();
        // A counted drawer sells nothing: the close is all that is left to do.
        if (shift?.Status == "declared" && MaySeeShift)
            Go(Screen.Shift);
        Invalidate();
    }

    private void StartSelling()
    {
        _start = null;
        // The shift may finish opening while its manager is already in Management.
        if (_beforeShift)
            (_beforeShift, _at) = (false, Screen.Management);
        Action<string> say = message => _toasts.Show(message, NoticeKind.Success);
        CounterPage? counter = null;
        // A page that was signed out may still be reading its basket. It has nothing more to show anyone.
        counter = new CounterPage(_till!, _cashier!, say, view =>
        {
            if (counter != _counter || _till is null)
                return;
            _customer?.Show(view);
            _ = view.ShowAsync(_till.Devices);
        });
        _counter = counter;
        _prices = new PricesPage(_till!, _cashier!, say);
        // Unsaved stock outlives the shift it was counted in.
        if (MaySeeStock && _stock?.Unsaved != true)
            _stock = new StockPage(_till!, _cashier!, say);
        _drawer = new DrawerPage(_till!, _cashier!, say, ShiftClosed);
        _sales = new SalesPage(_till!, _cashier!);
        _settings = new SettingsPage(_till!, _cashier!, say);
        _counter.Refresh(arrived: true);
        Invalidate();
    }

    [Command]
    private void Toasted() { }

    private async Task CloseAsync()
    {
        if (_till is { } till)
            await till.DisposeAsync().ConfigureAwait(false);
        _password?.Client.Dispose();
        _home?.Dispose();
    }
}
