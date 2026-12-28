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
    }

    private void Working()
    {
        // v1's numbers. Its Ctrl+1 is the dashboard, which v2 does not have yet.
        Shortcut(Keys.D2, KeyModifiers.Ctrl, GoCommand(Screen.Checkout));
        Shortcut(Keys.D3, KeyModifiers.Ctrl, GoCommand(Screen.Prices));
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
                    To("Sales", Screen.Sales, "Alt+P");
                    if (MaySetUp)
                        To("Settings", Screen.Settings, "Alt+T");
                }
                Spacer();
                Connection(_till!.Status);
                Text(_till.Register.RegisterName).Small().Muted();
                Text(_cashier!.Name).Small().Bold();
                Button("Sign out", SignOutCommand, ButtonKind.Ghost).MinHeight(44).Tooltip("Ctrl+Shift+L");
            }
            Divider();
            using (TabPanel().Grow().MinHeight(0))
                Place(
                    _at switch
                    {
                        Screen.Prices => _prices!,
                        Screen.Sales => _sales!,
                        Screen.Settings => _settings!,
                        _ => (View)_counter!,
                    }
                );
        }
    }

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
