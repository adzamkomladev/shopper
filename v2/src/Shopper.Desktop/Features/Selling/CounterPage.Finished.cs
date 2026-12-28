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
            Button("Next customer", ScanCommand, ButtonKind.Primary, id: "next").FillWidth().MinHeight(60).FontSize(18);
            Text("Or just scan the next item.").Small().Muted();
        }
    }

    /// <summary>
    /// The receipt as it will print. shortcut: shown, not printed; the printer arrives with the device work of a later day.
    /// </summary>
    private void Finished(ReceiptDocument sale)
    {
        using (Column(role: Role.Article, label: $"Receipt {sale.Header.ReceiptNumber}").Grow().Pad(24).ItemsCenter().ScrollY())
        using (Column().Width(360).Pad(24).Gap(8).Fill(Paper).Radius(4).Shadow(Colors.CardShadow).TextColor(Ink).KeepSize())
        {
            using (Column().ItemsCenter().Gap(2))
            {
                Text(sale.Header.Org).Lead().Bold().TextColor(Ink);
                Small(sale.Header.Branch);
                if (sale.Header.Tin is { } tin)
                    Small($"TIN {tin}");
            }
            Rule("number");
            Pair(sale.Header.ReceiptNumber ?? "", sale.Header.AccraTime[..16]);
            Pair(sale.Header.Cashier, sale.Header.Device);
            Rule("goods");
            foreach (var (row, line) in sale.Lines.Index())
                using (Column(id: row))
                {
                    var unit = line.Unit == "each" ? "" : $" {line.Unit}";
                    Pair(line.Name, Money.ToDecimal(line.Gross));
                    Text($"{Domain.Quantity.Format(line.QuantityThousandths)}{unit} × {Money.ToDecimal(line.UnitPrice)}")
                        .Small()
                        .TextColor(Faded);
                }
            Rule("total");
            if (sale.CashRounding != 0)
            {
                Pair("Subtotal", Money.ToDecimal(sale.Gross));
                Pair("Cash rounding", Money.ToDecimal(sale.CashRounding));
            }
            Pair("Total, GH₵", Money.ToDecimal(sale.Total), bold: true);
            using (Column(id: "tenders").Gap(8))
                foreach (var (row, tender) in sale.Tenders.Index())
                    using (Column(id: row))
                        Pair(tender.Kind == TenderKinds.Cash ? "Cash" : "Card", Money.ToDecimal(tender.Amount));
            Pair("Change", Money.ToDecimal(sale.Change));
            Rule("taxes");
            Pair("Before tax", Money.ToDecimal(sale.TaxSummary.Net));
            Pair("NHIL", Money.ToDecimal(sale.TaxSummary.Nhil));
            Pair("GETFund", Money.ToDecimal(sale.TaxSummary.Getfund));
            Pair("VAT", Money.ToDecimal(sale.TaxSummary.Vat));
            Rule("thanks");
            Text(sale.Footer).Small().TextColor(Ink).TextAlign(TextAlign.Center).FillWidth().Wrap();
        }
    }

    // Paper is white under any theme.
    private static ColorF Paper => ColorF.FromRgb(0xFFFFFF);
    private static ColorF Ink => ColorF.FromRgb(0x1C2526);

    private static ColorF Faded => ColorF.FromRgb(0x566162);

    private void Small(string text) => Text(text).Small().TextColor(Ink);

    private void Rule(string id) => Box(id: id).Height(1).FillWidth().Fill(ColorF.FromRgb(0xC9D2D3));

    private void Pair(string name, string value, bool bold = false)
    {
        using (Row(id: name).Gap(12))
        {
            Text(name).Small().Bold(bold).TextColor(Ink).Grow().Wrap();
            Text(value).Small().Bold(bold).TextColor(Ink);
        }
    }
}
