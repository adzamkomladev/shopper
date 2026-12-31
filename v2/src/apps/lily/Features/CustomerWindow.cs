using Shopper.Desktop.Devices;
using Shopper.Desktop.Selling;
using Shopper.Domain;
using Shopper.Domain.Receipts;
using Shopper.Domain.Sales;

namespace Shopper.Desktop.Features;

public sealed record CustomerLine(Guid Id, string Name, string Amount, long Gross);

/// <summary>
/// All a customer's screen may show: the goods and the totals. Who is buying, how they pay and who is selling have no
/// place in it, so they cannot leak into it.
/// </summary>
/// <param name="Change">Set once the sale is finished.</param>
public sealed record CustomerView(IReadOnlyList<CustomerLine> Lines, long Total, long? Change = null, bool Cash = false)
{
    public static readonly CustomerView Welcome = new([], 0);

    public static CustomerView Of(BasketView basket) =>
        new(
            [
                .. basket
                    .Quote.Lines.Where(l => l.Line is not null)
                    .Select(l => new CustomerLine(
                        l.Draft.Id,
                        l.Name,
                        Quantity.Format(l.Draft.QuantityThousandths) + (l.Line!.BaseUnit == "each" ? "" : $" {l.Line.BaseUnit}"),
                        l.Line.Tax.Gross
                    )),
            ],
            basket.Quote.Totals.Gross
        );

    public static CustomerView Of(ReceiptDocument receipt) =>
        new([], receipt.Total, receipt.Change, receipt.Tenders.Any(t => t.Kind == TenderKinds.Cash));

    public Task ShowAsync(DeviceDesk devices)
    {
        if (Change is { } change)
            return Cash
                ? devices.Display.ShowAsync($"Change GHS {Money.ToDecimal(change)}", "Thank you")
                : devices.Display.ShowAsync("Thank you");
        return Lines.LastOrDefault() is { } last
            ? devices.Display.ShowAsync(last.Name, $"Total GHS {Money.ToDecimal(Total)}")
            : devices.Display.ShowAsync("Welcome");
    }
}

/// <summary>The second window, turned to the customer. It only shows; nothing in it can be pressed.</summary>
public sealed class CustomerWindow : App
{
    private readonly string _shop;
    private CustomerView _view = CustomerView.Welcome;

    public CustomerWindow(string shop)
    {
        _shop = shop;
        Theme = Look.Theme;
    }

    public void Show(CustomerView view)
    {
        _view = view;
        if (view.Lines.Count > 0)
            ScrollIntoView(view.Lines[^1].Id);
        Invalidate();
    }

    protected override void Render()
    {
        using (Content("Your shopping").Pad(32).Gap(20))
        {
            Text(_shop).Heading().Bold().Ellipsis();
            if (_view.Change is { } change)
                using (Column().Grow().Gap(20).ItemsCenter().Justify(Justify.Center))
                {
                    Text("Thank you").FontSize(48).Bold();
                    Figure("Total", _view.Total, 32);
                    if (change > 0)
                        Figure("Change", change, 48);
                }
            else if (_view.Lines.Count == 0)
                using (Column().Grow().ItemsCenter().Justify(Justify.Center))
                    Text("Welcome").FontSize(48).Bold();
            else
            {
                using (Column().Grow().MinHeight(0).ScrollY())
                    foreach (var line in _view.Lines)
                        Line(line);
                Divider();
                Figure("Total", _view.Total, 48);
            }
        }
    }

    private void Line(CustomerLine line)
    {
        using (Row(id: line.Id).MinHeight(56).Gap(16).ItemsCenter().KeepSize())
        {
            Text(line.Name).FontSize(22).Grow().Ellipsis();
            Text(line.Amount).FontSize(20).Muted();
            Text(Money.ToDecimal(line.Gross)).FontSize(22).Bold().MinWidth(120).TextAlign(TextAlign.End);
        }
    }

    private void Figure(string label, long amount, float size)
    {
        using (Row().Gap(20).ItemsCenter().Justify(Justify.SpaceBetween).KeepSize())
        {
            Text(label).FontSize(28);
            // As at the till: Geist has no cedi sign, so the sign stands by itself.
            using (Row().Gap(8).ItemsBaseline())
            {
                Text("GH₵").FontSize(size * 0.62f).Bold().Muted();
                Text(Money.ToDecimal(amount)).FontSize(size).Bold();
            }
        }
    }
}
