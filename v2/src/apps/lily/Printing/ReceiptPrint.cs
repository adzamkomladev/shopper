using System.Globalization;
using System.Text.Json;
using Shopper.Domain;
using Shopper.Domain.Receipts;
using Shopper.Domain.Sales;

namespace Shopper.Desktop.Printing;

/// <summary>A receipt or credit note as the printer gets it: v1's layout, byte for byte.</summary>
internal static class ReceiptPrint
{
    public static byte[] Encode(ReceiptDocument receipt, string model, int paperMm, bool reprint, bool openDrawer)
    {
        var paper = new EscPos(PrinterModel.Named(model), paperMm).Start();
        if (openDrawer)
            paper.OpenDrawer();
        var refund = receipt.Kind == "refund";
        Head(paper, receipt, reprint, refund);
        foreach (var line in receipt.Lines)
        {
            var quantity = Quantity.Format(line.QuantityThousandths);
            paper.Fit(line.Name).Row($"  {quantity} x {Ghs(line.UnitPrice)}", Ghs(line.Gross));
            if (receipt.Buyer is not null && line.Net is { } net)
                paper.Row(
                    $"Before tax {quantity} x {Ghs(Money.MulRatio(net, Quantity.One, line.QuantityThousandths))}",
                    Ghs(net)
                );
        }
        paper.Rule();
        if (receipt.Header.VatInvoice)
            Taxes(paper, receipt.TaxSummary);
        paper.Rule().Bold(true).Row("TOTAL", Ghs(receipt.Total)).Bold(false);
        foreach (var tender in receipt.Tenders)
            Paid(paper, tender, refund);
        if (!refund)
            paper.Row("Change", Ghs(receipt.Change));
        paper.Feed(1);
        if (receipt is { Header.VatInvoice: true, Fiscal: { ValueKind: JsonValueKind.Object } signed })
            Signature(paper, signed);
        return paper.Centre().Fit(receipt.Footer).CutPaper();
    }

    private static void Head(EscPos paper, ReceiptDocument receipt, bool reprint, bool refund)
    {
        var header = receipt.Header;
        paper.Bold(true).Double(true).Centre().Line(EscPos.Cut(EscPos.Ascii(header.Org), paper.Columns / 2));
        paper.Double(false).Bold(false);
        if (header.Tin is { Length: > 0 } tin)
            paper.Centre().Fit($"TIN {tin}");
        paper.Centre().Fit(header.Branch);
        if (header.Address is { Length: > 0 } address)
            paper.Centre().Fit(address);
        if (reprint)
            paper.Bold(true).Line("*** REPRINT ***").Bold(false);
        if (refund)
        {
            paper.Bold(true).Double(true).Line("CREDIT NOTE").Double(false).Bold(false);
            paper.Centre().Fit($"Credit note for {receipt.RefundOf ?? "an earlier sale"}");
        }
        else
            paper.Bold(true).Line(header.VatInvoice ? "VAT INVOICE" : "RECEIPT").Bold(false);
        paper.Left();
        if (header.ReceiptNumber is { Length: > 0 } number)
            paper.Row(refund ? "Credit note" : "Receipt", number);
        paper.Row("Date", header.AccraTime).Row("Cashier", header.Cashier);
        if (receipt.Buyer is { } buyer)
            paper.Bold(true).Line("Buyer").Bold(false).Fit(buyer.Name).Fit($"TIN {buyer.Tin}");
        paper.Rule();
    }

    private static void Taxes(EscPos paper, ReceiptTax tax)
    {
        paper.Row("Net", Ghs(tax.Net)).Row("NHIL", Ghs(tax.Nhil)).Row("GETFund", Ghs(tax.Getfund));
        if (tax.Covid != 0)
            paper.Row("COVID", Ghs(tax.Covid));
        paper.Row("VAT", Ghs(tax.Vat));
    }

    private static void Paid(EscPos paper, ReceiptTender tender, bool refund)
    {
        if (refund)
        {
            var reference = tender.Reference is { Length: > 0 } given ? $" {given}" : "";
            paper.Row($"Refunded ({Way(tender.Kind)}{reference})", Ghs(tender.Amount));
            return;
        }
        paper.Row(Way(tender.Kind), Ghs(tender.Amount));
        if ((tender.ApprovalCode ?? tender.Reference ?? tender.Phone) is { Length: > 0 } detail)
            paper.Fit($"  {detail}");
    }

    /// <summary>The tax authority's mark. Present after the SDC signs and the till receives the mark.</summary>
    private static void Signature(EscPos paper, JsonElement signed)
    {
        if (signed.TryGetProperty("qr", out var qr) && qr.GetString() is { Length: > 0 } code)
            paper.Centre().Qr(code);
        paper.Centre().Fit($"E-VAT {signed.GetProperty("sdcId")} #{signed.GetProperty("counter")}").Feed(1);
    }

    /// <summary>"GHS 1234.50": no thousands comma, as v1 prints it.</summary>
    public static string Ghs(long amount) =>
        string.Create(CultureInfo.InvariantCulture, $"GHS {Money.ToDecimal(amount).Replace(",", "", StringComparison.Ordinal)}");

    public static string Way(string kind) =>
        kind switch
        {
            TenderKinds.Cash => "Cash",
            TenderKinds.Card => "Card",
            TenderKinds.Momo => "MoMo",
            TenderKinds.Credit => "On account",
            _ => "Points",
        };
}
