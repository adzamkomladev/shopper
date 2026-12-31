using Shopper.Desktop.Registers;
using Shopper.Domain.Access;

namespace Shopper.Desktop.Features.Selling;

public sealed partial class CounterPage
{
    private void LineKeys()
    {
        Shortcut(Keys.F3, BasketFocusCommand);
        Shortcut(Keys.C, KeyModifiers.Alt, BasketFocusCommand);
        Shortcut(Keys.O, KeyModifiers.Alt, PriceCommand);
        Shortcut(Keys.D, KeyModifiers.Alt, DiscountCommand);
    }

    [Command]
    private void BasketFocus() => Focus(Lines.Count == 0 ? "scan" : "basket");

    [Command]
    private void Price() => Adjust(discount: false);

    [Command]
    private void Discount() => Adjust(discount: true);

    private async void Adjust(bool discount)
    {
        if (_over is not null || Selected is not { Line: { } line } || Busy)
            return;
        if (discount && !cashier.May(Permissions.Discount))
        {
            Problem = "Your role cannot discount a sale.";
            return;
        }
        var shown = _basket;
        List<Manager>? managers = null;
        if (!discount && !cashier.May(Permissions.OverridePrice))
        {
            if (!await OnceAsync(async () => managers = await till.Approvals.ManagersAsync(Permissions.OverridePrice)))
                return;
        }
        var dialog = new PriceDialog(till, cashier, shown, line, discount, managers, saved =>
        {
            if (saved is not null)
            {
                Show(saved);
                Problem = null;
            }
            Answered();
        });
        Ask(dialog, "price-amount");
    }
}
