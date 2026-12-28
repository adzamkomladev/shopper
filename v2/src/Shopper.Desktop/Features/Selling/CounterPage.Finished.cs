using Shopper.Domain;
using Shopper.Domain.Receipts;
using Shopper.Domain.Sales;

namespace Shopper.Desktop.Features.Selling;

/// <summary>The sale is safely on this till. What matters now is the change, then the receipt, then the next customer.</summary>
public sealed partial class CounterPage
{
    private void Change(ReceiptDocument sale)
    {
        using (Column().Grow().Pad(24).Gap(16))
        {
            using (Row().Gap(8).ItemsCenter())
            {
                Icon(Icons.Check, role: Role.Decoration).Size(20).TextColor(Colors.Success);
                Text("Sale saved").Bold().TextColor(Colors.Success);
            }
            using (Column())
            {
                Text(sale.Change > 0 ? "Give change" : "Paid exactly").Muted();
                Amount(sale.Change > 0 ? sale.Change : sale.Paid, 52, sale.Change > 0 ? "Change" : "Paid");
                if (sale.Change > 0)
                    Text($"Paid {Money.ToDecimal(sale.Paid)} for {Money.ToDecimal(sale.Total)}").Muted();
            }
            Spacer();
            if (HasPrinter)
                Copies(till.Printing.Last, sale, printed: false, PrintCommand, ButtonKind.Standard);
            Button("Next customer", ScanCommand, ButtonKind.Primary, id: "next").FillWidth().MinHeight(60).FontSize(18);
            Text("Or just scan the next item.").Small().Muted();
        }
    }

    /// <summary>Whether this paper is on screen, with what became of it beside it.</summary>
    public bool Shows(string paper) => _finished?.Header.ReceiptNumber == paper;

    [Command]
    private async void Print()
    {
        if (_finished is { } sale)
            await CopyAsync(till, cashier, sale);
    }
}
