using Shopper.Domain.Access;

namespace Shopper.Desktop.Features;

public sealed partial class TillApp
{
    private bool _help;

    [Command]
    private void Help() => _help = !_help;

    private void Keyboard()
    {
        if (!_help)
            return;
        using (Dialog().Width(540).Pad(24).Gap(12).OnDismiss(HelpCommand))
        {
            DialogTitle("Keyboard shortcuts");
            Hint("Scan or search", "F2");
            Hint("Change quantity", "F4");
            Hint("Basket or price override", "F3 / Alt+O");
            if (_cashier!.May(Permissions.Discount))
                Hint("Line discount", "Alt+D");
            Hint("Hold or recall", "F6 / F7");
            Hint("Add a customer or create invoice", "Alt+U / Alt+I");
            Hint("Go to payment", "Ctrl+Enter");
            Hint("Cash, mobile money or card", "Alt+1 / 2 / 3");
            Hint("Charge from payment", "F5");
            Hint("Checkout or previous sales", "Alt+S / Alt+P");
            if (MaySeeShift)
                Hint("Shift", "Alt+H");
            if (_cashier!.May(Permissions.OpenShift))
                Hint("Cash drop or open without sale", "Alt+K / Alt+J");
            if (MayManage)
                Hint("Management", "Ctrl+1");
            if (MaySeeStock)
                Hint("Stock", "Ctrl+4");
            Hint("Sync or register status", "F8 / F10");
            Hint("Sign out", "Ctrl+Shift+L");
            Button("Close help", HelpCommand, ButtonKind.Primary).Tooltip("Esc").MinHeight(48);
        }
    }

    private void Hint(string action, string keys)
    {
        using (Row(id: action).ItemsCenter().Gap(12))
        {
            Text(action).Grow();
            Text(keys).Bold();
        }
    }
}
