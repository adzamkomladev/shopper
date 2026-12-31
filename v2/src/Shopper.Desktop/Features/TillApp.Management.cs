using Shopper.Contracts;
using Shopper.Desktop.Features.Management;
using Shopper.Desktop.Features.Start;
using Shopper.Domain.Access;
using Shopper.Sync;

namespace Shopper.Desktop.Features;

/// <summary>
/// Running the shop from this window: as a tab for till staff, before a shift is open, or by itself after a password
/// sign-in. A password sign-in never shares a client or a session with the till.
/// </summary>
public sealed partial class TillApp
{
    private sealed record PasswordSession(ShopClient Client, DeskLogin Who);

    private ManagementPage? _management;
    private OfficePage? _door;
    private PasswordSession? _password;

    /// <summary>Management is open over the page that opens a shift.</summary>
    private bool _beforeShift;

    /// <summary>Any right that opens a section on a till. The server still decides which sections and tasks are shown.</summary>
    private bool MayManage =>
        _cashier is { } cashier
        && (
            cashier.May(Permissions.ReadProducts)
            || cashier.May(Permissions.ReadCustomers)
            || cashier.May(Permissions.ReadStock)
            || cashier.May("order.read")
            || cashier.May(Permissions.ReadReports)
        );

    private bool ManagingAlone => _password is not null || _beforeShift;

    private void ManagementAlone()
    {
        Shortcut(Keys.L, KeyModifiers.Ctrl | KeyModifiers.Shift, SignOutCommand);
        if (_beforeShift)
            Shortcut(Keys.D2, KeyModifiers.Ctrl, LeaveManagementCommand);
        using (Column().Grow())
        {
            using (Row().MinHeight(56).PadX(24).Gap(16).ItemsCenter().Fill(Colors.Surface).KeepSize())
            {
                Icon(Look.Receipt, role: Role.Decoration).Size(24).TextColor(Colors.AccentText);
                Text("Management").Bold();
                Spacer();
                Text(_password?.Who.Name ?? _cashier!.Name).Small().Bold().Ellipsis().MaxWidth(240);
                if (_beforeShift)
                    Button("Back to the shift", LeaveManagementCommand).MinHeight(44).Tooltip("Ctrl+2");
                Button("Sign out", SignOutCommand, ButtonKind.Ghost).MinHeight(44).Tooltip("Ctrl+Shift+L");
            }
            Divider();
            using (Column().Grow().MinHeight(0))
                Place(_management!);
        }
    }

    private void ManageBeforeShift()
    {
        _beforeShift = true;
        _management!.Open();
        Invalidate();
    }

    [Command]
    private void LeaveManagement() => _beforeShift = false;

    /// <summary>Asks for an email and password. The page underneath keeps whatever was typed on it.</summary>
    private void AskForPassword()
    {
        _door = new OfficePage(_till?.Register, PasswordAccepted, CloseDoor);
        _door.Open();
        Invalidate();
    }

    private void CloseDoor()
    {
        _door = null;
        Invalidate();
    }

    private void PasswordAccepted(ShopClient client, DeskLogin who)
    {
        (_door, _password) = (null, new PasswordSession(client, who));
        // The till underneath hears of a change from the server, as every other till does.
        _management = new ManagementPage(client, who.Token, () => { });
        _management.Open();
        Invalidate();
    }

    private void LeavePassword(PasswordSession session)
    {
        (_password, _management, _leaving) = (null, null, null);
        session.Client.Dispose();
        if (_till is not null)
            AskWho();
        Invalidate();
    }
}
