using Shopper.Domain;
using Shopper.Domain.Receipts;
using Shopper.Domain.Sales;

namespace Shopper.Desktop.Features;

/// <summary>A receipt or credit note on screen, laid out as the printer lays it out.</summary>
public abstract partial class TillPage
{
    protected void Paper(ReceiptDocument paper)
    {
        var refund = paper.Kind == "refund";
        using (
            Column(
                    id: paper.SaleId,
                    role: Role.Article,
                    label: $"{(refund ? "Credit note" : "Receipt")} {paper.Header.ReceiptNumber}"
                )
                .Width(360)
                .Pad(24)
                .Gap(8)
                .Fill(White)
                .Radius(4)
                .Shadow(Colors.CardShadow)
                .TextColor(Ink)
                .KeepSize()
        )
        {
            using (Column().ItemsCenter().Gap(2))
            {
                Text(paper.Header.Org).Lead().Bold().TextColor(Ink);
                Small(paper.Header.Branch);
                if (paper.Header.Tin is { } tin)
                    Small($"TIN {tin}");
                if (refund)
                    Text($"Credit note for {paper.RefundOf}").Small().Bold().TextColor(Ink);
            }
            Rule("number");
            Pair(paper.Header.ReceiptNumber ?? "", paper.Header.AccraTime[..16]);
            Pair(paper.Header.Cashier, paper.Header.Device);
            if (paper.Buyer is { } buyer)
                Pair(buyer.Name, $"TIN {buyer.Tin}");
            Rule("goods");
            foreach (var (row, line) in paper.Lines.Index())
                using (Column(id: row))
                {
                    var unit = line.Unit == "each" ? "" : $" {line.Unit}";
                    Pair(line.Name, Money.ToDecimal(line.Gross));
                    Text($"{Quantity.Format(line.QuantityThousandths)}{unit} × {Money.ToDecimal(line.UnitPrice)}")
                        .Small()
                        .TextColor(Faded);
                }
            Rule("total");
            Totals(paper, refund);
            Rule("taxes");
            Pair("Before tax", Money.ToDecimal(paper.TaxSummary.Net));
            Pair("NHIL", Money.ToDecimal(paper.TaxSummary.Nhil));
            Pair("GETFund", Money.ToDecimal(paper.TaxSummary.Getfund));
            if (paper.TaxSummary.Covid != 0)
                Pair("COVID-19", Money.ToDecimal(paper.TaxSummary.Covid));
            Pair("VAT", Money.ToDecimal(paper.TaxSummary.Vat));
            Rule("thanks");
            Text(paper.Footer).Small().TextColor(Ink).TextAlign(TextAlign.Center).FillWidth().Wrap();
        }
    }

    private void Totals(ReceiptDocument paper, bool refund)
    {
        if (paper.CashRounding != 0)
        {
            Pair("Subtotal", Money.ToDecimal(paper.Gross));
            Pair("Cash rounding", Money.ToDecimal(paper.CashRounding));
        }
        Pair(refund ? "Refunded, GH₵" : "Total, GH₵", Money.ToDecimal(paper.Total), bold: true);
        if (refund && paper.Gross + paper.CashRounding - paper.Total is > 0 and var kept)
            Pair("Back on account or in points", Money.ToDecimal(kept));
        using (Column(id: "tenders").Gap(8))
            foreach (var (row, tender) in paper.Tenders.Index())
                using (Column(id: row))
                    Pair(
                        Look.PaidBy(tender.Kind) + (tender.Phone is { Length: >= 4 } phone ? $", {phone[^4..]}" : ""),
                        Money.ToDecimal(tender.Amount)
                    );
        if (!refund)
            Pair("Change", Money.ToDecimal(paper.Change));
    }

    // Paper is white under any theme.
    private static ColorF White => ColorF.FromRgb(0xFFFFFF);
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
