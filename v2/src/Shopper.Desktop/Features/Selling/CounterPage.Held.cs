using Shopper.Desktop.Selling;
using Shopper.Domain;

namespace Shopper.Desktop.Features.Selling;

/// <summary>Sales put aside while somebody fetches their purse.</summary>
public sealed partial class CounterPage
{
    private readonly TextEditor _name = new() { MaxLength = 60 };
    private IReadOnlyList<HeldSale> _held = [];
    private bool _naming;

    private void Naming()
    {
        if (!_naming)
            return;
        using (Dialog().Width(420).Pad(24).Gap(16).OnDismiss(LeaveNameCommand))
        {
            DialogTitle("Hold this sale");
            using (Field("Whose is it?", null, "Optional. Something you will know them by", id: "name"))
                Entry(_name, "name", _basket.Customer?.Name ?? "Blue shirt").OnKey(Keys.Enter, PutAsideCommand);
            using (Row().Gap(8))
            {
                Button("Cancel", LeaveNameCommand).MinHeight(48);
                Spacer();
                Button("Hold the sale", PutAsideCommand, ButtonKind.Primary).MinHeight(48);
            }
        }
    }

    /// <summary>Between customers, the sales on hold are what the cashier may want next.</summary>
    private void OnHold()
    {
        if (_held.Count == 0)
            return;
        using (Column(id: "held", role: Role.Region, label: "On hold").PadX(24).PadY(16).Gap(8).KeepSize())
        {
            Text("On hold").Bold();
            foreach (var sale in _held)
                using (
                    Row(id: sale.Id, role: Role.Button, label: $"Go on with {Title(sale)}")
                        .MinHeight(56)
                        .PadX(16)
                        .Gap(12)
                        .ItemsCenter()
                        .Fill(Colors.Surface)
                        .HoverFill(Colors.Hover)
                        .Border(1, Colors.Border)
                        .Radius(8)
                        .Focusable()
                        .OnClick(RecallCommand(sale))
                )
                {
                    using (Column().Grow().MinWidth(0))
                    {
                        Text(Title(sale)).Bold().Ellipsis();
                        Text(Goods(sale)).Small().Muted().Ellipsis();
                    }
                    Text($"{sale.HeldAt:HH:mm}").Small().Muted();
                }
        }
    }

    private static string Title(HeldSale sale) => sale.Name ?? sale.Customer ?? sale.First;

    private static string Goods(HeldSale sale)
    {
        var goods =
            (sale.Name ?? sale.Customer) is null ? $"{sale.Items} {(sale.Items == 1 ? "product" : "products")}"
            : sale.Items == 1 ? sale.First
            : $"{sale.First} and {sale.Items - 1} more";
        return sale.Paid > 0 ? $"{goods}, {Money.ToDecimal(sale.Paid)} already paid" : goods;
    }

    [Command]
    private void Hold()
    {
        if (_finished is not null || Lines.Count == 0)
            return;
        _name.SetText("");
        _naming = true;
        Focus("name");
    }

    [Command]
    private void LeaveName()
    {
        _naming = false;
        Focus("scan");
    }

    [Command]
    private async void PutAside()
    {
        LeaveName();
        await ChangeAsync(() => till.Counter.HoldAsync(cashier, _name.Value));
        if (Problem is null)
            ClearPayment();
        await TakeStockAsync();
    }

    /// <summary>F7 goes to the sales on hold. With goods in the basket it says what has to happen to them first.</summary>
    [Command]
    private void Held()
    {
        NextCustomer();
        if (_held.Count == 0)
            Problem = "No sale is on hold.";
        else if (Lines.Count > 0)
            Problem = "Hold or finish this sale first, then open the other one.";
        else
            Focus(_held[0].Id);
    }

    [Command]
    private async void Recall(HeldSale sale)
    {
        Focus("scan");
        await ChangeAsync(() => till.Counter.RecallAsync(cashier, sale.Id));
        await TakeStockAsync();
    }

    private async Task TakeStockAsync()
    {
        _held = await till.Counter.HeldAsync(cashier);
        Invalidate();
    }
}
