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
        Shift,
    }

    private void Working()
    {
        // v1's numbers. Its Ctrl+1 is the dashboard, which v2 does not have yet.
        Shortcut(Keys.F1, HelpCommand);
        Shortcut(Keys.Slash, KeyModifiers.Ctrl, HelpCommand);
        Shortcut(Keys.S, KeyModifiers.Alt, GoCommand(Screen.Checkout));
        Shortcut(Keys.D2, KeyModifiers.Ctrl, GoCommand(Screen.Checkout));
        Shortcut(Keys.D3, KeyModifiers.Ctrl, GoCommand(Screen.Prices));
        if (MaySeeStock)
            Shortcut(Keys.D4, KeyModifiers.Ctrl, GoCommand(Screen.Stock));
        Shortcut(Keys.P, KeyModifiers.Alt, GoCommand(Screen.Sales));
        if (MaySeeShift)
        {
            Shortcut(Keys.H, KeyModifiers.Alt, GoCommand(Screen.Shift));
            if (_cashier!.May(Permissions.OpenShift))
            {
                Shortcut(Keys.K, KeyModifiers.Alt, DropCommand(false));
                Shortcut(Keys.J, KeyModifiers.Alt, DropCommand(true));
            }
        }
        if (MaySetUp)
            Shortcut(Keys.T, KeyModifiers.Alt, GoCommand(Screen.Settings));
        Shortcut(Keys.F8, SyncCommand);
        Shortcut(Keys.F10, ToggleStatusCommand);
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
                    if (MaySeeShift)
                        To("Shift", Screen.Shift, "Alt+H");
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
                if (!Below(1200))
                    Button("Help", HelpCommand, ButtonKind.Ghost).MinHeight(44).Tooltip("F1");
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
                        Screen.Shift => _drawer!,
                        _ => (View)_counter!,
                    }
                );
            Keyboard();
            RegisterStatus();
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
            Button(Server(status.Server), ToggleStatusCommand, ButtonKind.Ghost).MinHeight(44).Tooltip("Register status · F10");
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
        else if (screen == Screen.Shift)
            _drawer!.Open();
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

    [Command]
    private void Sync() => _till?.Nudge();
}
