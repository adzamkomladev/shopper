using Shopper.Desktop.Features.Drawer;
using Shopper.Desktop.Features.Start;
using Shopper.Domain.Access;
using Shopper.Domain.Shifts;

namespace Shopper.Desktop.Features;

/// <summary>From an open shift to a closed one, and on to the next.</summary>
public sealed partial class TillApp
{
    private DrawerPage? _drawer;

    private bool MaySeeShift =>
        _cashier!.May(Permissions.OpenShift) || _cashier.May(Permissions.ReadShifts) || _cashier.May(Permissions.ReadReports);

    [Command]
    private void Drop(bool noSale)
    {
        _at = Screen.Shift;
        _drawer!.OpenDrop(noSale);
    }

    /// <summary>The selling screens go with the shift. Baskets are on disk, and unsaved stock stays with its own page.</summary>
    private void ShiftClosed(DrawerPage sender, ZReport report)
    {
        if (sender != _drawer)
            return;
        (_counter, _prices, _sales, _settings, _drawer, _at) = (null, null, null, null, null, Screen.Checkout);
        var page = new ClosedPage(_cashier!, report, OpenNext, SignOut, MayManage ? ManageBeforeShift : null);
        _start = page;
        page.Open();
        Invalidate();
    }

    private void OpenNext()
    {
        _start = new ShiftPage(_till!, _cashier!, StartSelling, SignOut, MayManage ? ManageBeforeShift : null);
        Invalidate();
    }
}
