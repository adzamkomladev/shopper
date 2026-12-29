using Shopper.Desktop.Features.Prices;
using Shopper.Desktop.Features.Sales;
using Shopper.Desktop.Features.Selling;
using Shopper.Desktop.Features.Settings;
using Shopper.Desktop.Features.Start;
using Shopper.Desktop.Features.Stock;
using Shopper.Desktop.Printing;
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
    private PrintJob? _told;
    private Screen _at;
    private Leaving? _leaving;
    private bool _discarded;
    private string? _stopped;
    private (string?, int, int) _heard;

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
                _start = new EnrolPage(home, Joined);
        }
        catch (LocalStoreException broken)
        {
            _stopped = broken.Message;
        }
    }

    internal Task Closing { get; private set; } = Task.CompletedTask;

    public override void OnClosed(UiContext ui)
    {
        // Everything sold is already on disk. This only lets go of the file and the connection.
        // Closing stops the window dispatcher. Shutdown continuations must finish without it.
        Closing = Task.Run(CloseAsync);
        base.OnClosed(ui);
    }

    protected override void Render()
    {
        if (_stopped is { } why)
            Stopped(why);
        else if (_cashier is not null && _counter is not null)
            Working();
        else if (_start is { } page)
            Place(page);
        else
            using (Content("Shopper").ItemsCenter().Justify(Justify.Center))
                Spinner(label: "Opening this till").Size(28);
        // Bottom left: the price it speaks of and the button that takes money are both on the right.
        Toasts(_toasts, ToastedCommand).Pin(Align.Start, Align.End, 24, -72);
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
        _till.Connect();
        AskWho();
    }

    private void AskWho()
    {
        (_stock, _leaving) = (null, null);
        (_cashier, _counter, _prices, _sales, _settings, _at) = (null, null, null, null, null, Screen.Checkout);
        var page = new SignInPage(_till!, SignedIn);
        _start = page;
        page.Open();
    }

    private async void SignedIn(Cashier cashier)
    {
        _cashier = cashier;
        if (await _till!.Shifts.CurrentAsync() is null)
            _start = new ShiftPage(_till, cashier, StartSelling, SignOut);
        else
            StartSelling();
        Invalidate();
    }

    private void StartSelling()
    {
        _start = null;
        Action<string> say = message => _toasts.Show(message, NoticeKind.Success);
        _counter = new CounterPage(_till!, _cashier!, say);
        _prices = new PricesPage(_till!, _cashier!, say);
        if (MaySeeStock)
            _stock = new StockPage(_till!, _cashier!, say);
        _sales = new SalesPage(_till!, _cashier!);
        _settings = new SettingsPage(_till!, _cashier!, say);
        _counter.Refresh(arrived: true);
        Invalidate();
    }

    /// <summary>Sales, prices or the connection changed. New prices and MoMo answers also reach the basket on screen.</summary>
    [Command]
    private void Synced()
    {
        var heard = (_till?.Status.Cursor, _till?.Status.News ?? 0, _till?.Status.Blocked ?? 0);
        if (heard == _heard)
            return;
        _heard = heard;
        _counter?.Refresh(arrived: false);
        _prices?.Refresh();
        _sales?.Refresh();
        if (_at == Screen.Stock)
            _stock?.Refresh();
    }

    /// <summary>A paper came out, or did not. When the screen it belongs to is gone, whoever is at the till is told here.</summary>
    [Command]
    private void Printed()
    {
        if (_till?.Printing.Last is not { Outcome: PrintOutcome.Failed } job || job == _told)
            return;
        _told = job;
        var shown = job.Paper is { } paper && (_at == Screen.Sales ? _sales?.Shows(paper) : _counter?.Shows(paper)) == true;
        if (!shown)
            _toasts.Show(
                job.Paper is null ? job.Problem! : $"{job.Paper} did not print. {job.Problem}",
                NoticeKind.Error,
                timeout: 12
            );
    }

    [Command]
    private void Toasted() { }

    private async Task CloseAsync()
    {
        if (_till is { } till)
            await till.DisposeAsync().ConfigureAwait(false);
        _home?.Dispose();
    }
}
