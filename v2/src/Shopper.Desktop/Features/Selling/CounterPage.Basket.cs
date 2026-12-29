using Shopper.Domain;
using Shopper.Domain.Access;
using Shopper.Domain.Sales;

namespace Shopper.Desktop.Features.Selling;

/// <summary>The goods, large enough to read from where the customer stands.</summary>
public sealed partial class CounterPage
{
    private bool _emptying;

    private void Basket()
    {
        if (Problem is not null)
            using (Column().Pad(12).KeepSize())
                ProblemBanner();
        if (Lines.Count == 0)
        {
            Between();
            OnHold();
            return;
        }
        using (ListBox(id: "basket", label: "Basket").Grow().MinHeight(0).ScrollY())
            foreach (var (row, line) in Lines.Index())
                Line(row, line);
    }

    private void Between()
    {
        using (Column().Grow().ItemsCenter().Justify(Justify.Center).Gap(10))
        {
            if (Ready)
            {
                Text("Ready for the next customer").Heading().Bold();
                Text("Scan the first item, or type its name.").Muted();
                if (_last is { } last)
                    Text(
                            $"Last sale {last.Header.ReceiptNumber}: {Money.ToDecimal(last.Total)}, change {Money.ToDecimal(last.Change)}"
                        )
                        .Small()
                        .Muted()
                        .Margin(new Edges(Top: 16));
                return;
            }
            Spinner().Size(28);
            Text("Getting the shop’s products").Heading().Bold();
            Text("This happens once. It needs the shop’s server.").Muted();
        }
    }

    private void Line(int row, QuotedLine quoted)
    {
        var id = quoted.Draft.Id;
        var selected = id == _selected;
        using (
            ListItem(selected, PickCommand(quoted), id: id)
                .MinHeight(72)
                .PadX(24)
                .PadY(8)
                .Gap(16)
                .ItemsCenter()
                .Radius(0)
                .BorderStart(4, Edge(selected))
                .KeepSize()
        )
        {
            using (Column().Grow().MinWidth(0).Gap(2))
            {
                Text(quoted.Name).FontSize(17).Bold().Ellipsis();
                if (quoted.Line is { } priced)
                {
                    Text($"{Money.ToDecimal(priced.Tax.UnitPrice)} {Look.Each(priced.BaseUnit)}").Small().Muted();
                    if (priced.Discount > 0)
                        Text($"{Money.ToDecimal(priced.Discount)} off this line").Small().Muted();
                }
                else
                    Text(quoted.Message ?? "This cannot be sold.").Small().TextColor(Colors.Error).Wrap();
            }
            Quantity(quoted, quoted.Line?.BaseUnit ?? "each");
            Text(quoted.Line is { } line ? Money.ToDecimal(line.Tax.Gross) : "–")
                .Width(108)
                .TextAlign(TextAlign.End)
                .FontSize(18)
                .Bold();
            Button(Icons.Close, RemoveCommand(quoted), ButtonKind.Ghost, label: $"Remove {quoted.Name}")
                .Size(44)
                .Tooltip("Remove")
                .Focusable(false);
        }
        Divider(id: row);
    }

    private void Quantity(QuotedLine quoted, string unit)
    {
        var id = quoted.Draft.Id;
        var amount = quoted.Draft.QuantityThousandths;
        using (Row().Gap(4).ItemsCenter().KeepSize())
        {
            if (_editing == id)
            {
                TextField(_quantity, id: "quantity", label: $"Quantity of {quoted.Name}")
                    .Width(96)
                    .MinHeight(44)
                    .FontSize(18)
                    .OnKey(Keys.Enter, SetQuantityCommand)
                    .OnKey(Keys.Escape, LeaveQuantityCommand);
                return;
            }
            // Weighed goods change by weighing again or by typing, never by one whole kilogram.
            if (unit == "each")
                Button(Icons.Minus, FewerCommand(quoted), ButtonKind.Ghost, label: $"One fewer {quoted.Name}")
                    .Size(44)
                    .Focusable(false)
                    .Disabled(amount <= Domain.Quantity.One);
            Button(Domain.Quantity.Format(amount), EditCommand(quoted), label: $"Quantity of {quoted.Name}")
                .MinWidth(64)
                .MinHeight(44)
                .FontSize(18)
                .Focusable(false);
            if (unit != "each")
                Text(unit).Small().Muted().Width(24);
            else
                Button(Icons.Plus, MoreCommand(quoted), ButtonKind.Ghost, label: $"One more {quoted.Name}")
                    .Size(44)
                    .Focusable(false);
        }
    }

    private void Hints()
    {
        Plugged();
        Divider();
        using (Row().MinHeight(56).PadX(24).PadY(6).Gap(ByWidth(1200, 14, 20)).ItemsCenter().WrapItems().KeepSize())
        {
            foreach (var (key, does) in Useful())
                using (Row(id: key).Gap(6).ItemsCenter())
                {
                    Text(key).Small().Bold();
                    Text(does).Small().Muted();
                }
            Spacer();
            if (Selected?.Line is not null)
            {
                Button("Price", PriceCommand, ButtonKind.Ghost).MinHeight(44).Tooltip("Alt+O");
                if (cashier.May(Permissions.Discount))
                    Button("Discount", DiscountCommand, ButtonKind.Ghost).MinHeight(44).Tooltip("Alt+D");
            }
            Button("Hold", HoldCommand, ButtonKind.Ghost).MinHeight(44).Disabled(Lines.Count == 0).Tooltip("F6");
            Button("Empty basket", AskToEmptyCommand, ButtonKind.Ghost).MinHeight(44).Disabled(Lines.Count == 0).Tooltip("F11");
        }
    }

    /// <summary>Only the keys that do something now.</summary>
    private (string, string)[] Useful() =>
        Lines.Count > 0 && Below(1200) ? [("F1", "help"), ("F2", "scan"), ("F5", "payment")]
        : Lines.Count > 0 ? [("F2", "scan"), ("↑↓", "choose line"), ("F4", "quantity"), ("Del", "remove"), ("F5", "payment")]
        : _held.Count > 0 ? [("F1", "help"), ("F2", "scan"), ("F7", "sales on hold")]
        : [("F1", "help"), ("F2", "scan")];

    [Command]
    private void Pick(QuotedLine line)
    {
        _selected = line.Draft.Id;
        ScrollIntoView(line.Draft.Id);
    }

    [Command]
    private async void Remove(QuotedLine line)
    {
        Focus("scan");
        await ChangeAsync(() => till.Counter.RemoveAsync(cashier, line.Draft.Id));
    }

    [Command]
    private void AskToEmpty() => _emptying = _finished is null && (Lines.Count > 0 || Problem is not null);

    [Command]
    private void Keep() => _emptying = false;

    [Command]
    private async void Empty()
    {
        _emptying = false;
        Focus("scan");
        await ChangeAsync(() => till.Counter.EmptyAsync(cashier));
        if (Problem is null)
            ClearPayment();
    }
}
