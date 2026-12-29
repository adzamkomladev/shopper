using Shopper.Desktop.Sync;
using Shopper.Domain.Access;

namespace Shopper.Desktop.Features;

/// <summary>The bar over every working screen: where you are, who you are, and whether the shop's server can hear you.</summary>
public sealed partial class TillApp
{
    private enum Screen
    {
        Checkout,
        Prices,
        Sales,
        Settings,
        Stock,
    }

    private enum Leaving
    {
        SignOut,
        Close,
    }

    private void Working()
    {
        // v1's numbers. Its Ctrl+1 is the dashboard, which v2 does not have yet.
        Shortcut(Keys.D2, KeyModifiers.Ctrl, GoCommand(Screen.Checkout));
        Shortcut(Keys.D3, KeyModifiers.Ctrl, GoCommand(Screen.Prices));
        if (MaySeeStock)
            Shortcut(Keys.D4, KeyModifiers.Ctrl, GoCommand(Screen.Stock));
        Shortcut(Keys.P, KeyModifiers.Alt, GoCommand(Screen.Sales));
        if (MaySetUp)
            Shortcut(Keys.T, KeyModifiers.Alt, GoCommand(Screen.Settings));
        Shortcut(Keys.F8, SyncCommand);
        Shortcut(Keys.L, KeyModifiers.Ctrl | KeyModifiers.Shift, SignOutCommand);
        using (Column().Grow())
        {
            using (Row().MinHeight(56).PadX(24).Gap(16).ItemsCenter().Fill(Colors.Surface).KeepSize())
            {
                Icon(Look.Receipt, role: Role.Decoration).Size(24).TextColor(Colors.AccentText);
                using (Tabs(label: "Screens"))
                {
                    To("Checkout", Screen.Checkout, "Ctrl+2");
                    To("Prices", Screen.Prices, "Ctrl+3");
                    if (MaySeeStock)
                        To("Stock", Screen.Stock, "Ctrl+4");
                    To("Sales", Screen.Sales, "Alt+P");
                    if (MaySetUp)
                        To("Settings", Screen.Settings, "Alt+T");
                }
                Spacer();
                Connection(_till!.Status);
                if (!Below(1200))
                    Text(_till.Register.RegisterName).Small().Muted().Ellipsis().MaxWidth(160);
                Text(_cashier!.Name)
                    .Small()
                    .Bold()
                    .Ellipsis()
                    .MaxWidth(ByWidth(1200, 115, 180))
                    .Tooltip(_till.Register.RegisterName);
                Button("Sign out", SignOutCommand, ButtonKind.Ghost).MinHeight(44).Tooltip("Ctrl+Shift+L");
            }
            Divider();
            using (TabPanel().Grow().MinHeight(0))
                Place(
                    _at switch
                    {
                        Screen.Prices => _prices!,
                        Screen.Stock => _stock!,
                        Screen.Sales => _sales!,
                        Screen.Settings => _settings!,
                        _ => (View)_counter!,
                    }
                );
            if (_leaving is { } way)
                using (Dialog().Width(480).Pad(24).Gap(16).OnDismiss(StayCommand))
                {
                    DialogTitle("Discard unsaved stock?");
                    Text("The count or delivery on the Stock screen has not been saved.").Wrap();
                    using (Row().Gap(12))
                    {
                        Spacer();
                        Button("Cancel", StayCommand).MinHeight(48);
                        var action = way == Leaving.Close ? "Discard and close" : "Discard and sign out";
                        Button(action, DiscardCommand, ButtonKind.Destructive).MinHeight(48);
                    }
                }
        }
    }

    private bool MaySeeStock => _cashier!.May(Permissions.ReadStock) || _cashier.May(Permissions.WriteStock);

    private bool MaySetUp => _cashier!.May(Permissions.ShopSettings);

    private void To(string name, Screen screen, string keys) =>
        Tab(name, _at == screen, GoCommand(screen), id: name).MinHeight(48).Center().Tooltip(keys);

    /// <summary>
    /// Being offline is ordinary, so it is said calmly and in words. Only a sale the server refused needs somebody.
    /// </summary>
    private void Connection(SyncStatus status)
    {
        var colour =
            status.Blocked > 0 || status.Server is ServerState.Refused or ServerState.Outdated ? Colors.Error
            : status.Server == ServerState.Online ? Colors.Success
            : Colors.Warning;
        using (Row(role: Role.Status).Gap(8).ItemsCenter().Tooltip(status.Problem))
        {
            Box().Size(8).Radius(4).Fill(colour);
            Text(Server(status.Server)).Small();
            if (status.Blocked > 0)
                Text($"{status.Blocked} refused, call support").Small().Bold().TextColor(Colors.Error);
            else if (status.Pending > 0)
                Text($"{status.Pending} to send").Small().Muted();
        }
    }

    private static string Server(ServerState server) =>
        server switch
        {
            ServerState.Online => "Online",
            ServerState.Connecting => "Connecting…",
            ServerState.Offline => "Offline, still selling",
            ServerState.Refused => "The server refused this till",
            _ => "This till needs an update",
        };

    [Command]
    private void Go(Screen screen)
    {
        _at = screen;
        if (screen == Screen.Checkout)
            _counter!.Refresh(arrived: true);
        else if (screen == Screen.Stock)
            _stock!.Open();
        else if (screen == Screen.Prices)
        {
            _prices!.Refresh();
            Focus("search");
        }
        else if (screen == Screen.Sales)
        {
            _sales!.Refresh();
            Focus("sales");
        }
        else
        {
            _settings!.Refresh();
            Focus("settings");
        }
    }

    /// <summary>A person closing the window is asked first. A computer shutting down is not held up.</summary>
    public override bool OnCloseRequested(UiContext ui, CloseReason reason)
    {
        if (_discarded || _stock?.Unsaved != true || reason is CloseReason.Shutdown or CloseReason.LogOff)
            return base.OnCloseRequested(ui, reason);
        _leaving = Leaving.Close;
        Invalidate();
        return false;
    }

    [Command]
    private void SignOut()
    {
        if (_stock?.Unsaved == true)
            _leaving = Leaving.SignOut;
        else
            Leave();
    }

    [Command]
    private void Stay() => _leaving = null;

    [Command]
    private void Discard()
    {
        if (_leaving == Leaving.SignOut)
            Leave();
        else
        {
            _discarded = true;
            Context.Quit();
        }
    }

    private async void Leave()
    {
        if (_cashier is not { } leaving)
            return;
        AskWho();
        await _till!.SignIn.SignOutAsync(leaving);
    }

    [Command]
    private void Sync() => _till?.Nudge();
}
