using System.Security.Cryptography;
using System.Text.Json;

namespace Shopper.Domain.Receipts;

/// <summary>A portable 80 mm receipt. Lines and amounts come from the issued document, including old tax rules.</summary>
public sealed record ReceiptPdf(byte[] Bytes, string Sha256)
{
    public static ReceiptPdf Create(ReceiptDocument receipt)
    {
        var paper = new PdfPaper();
        var header = receipt.Header;
        paper.Line(header.Org, true);
        paper.Line(header.Branch);
        paper.Line(header.Address);
        if (!string.IsNullOrWhiteSpace(header.Tin))
            paper.Line($"TIN {header.Tin}");
        paper.Rule();
        var refund = receipt.Kind == "refund";
        paper.Line(
            refund ? "CREDIT NOTE"
                : header.VatInvoice ? "VAT INVOICE"
                : "RECEIPT",
            true
        );
        paper.Line(header.ReceiptNumber ?? receipt.SaleId.ToString());
        if (refund)
            paper.Line($"For {receipt.RefundOf}");
        paper.Line($"{header.AccraTime}  {header.TimeZone}");
        paper.Line($"Cashier  {header.Cashier}");
        if (receipt.Buyer is { } buyer)
        {
            paper.Line(buyer.Name);
            paper.Line($"TIN {buyer.Tin}");
        }
        paper.Rule();
        foreach (var item in receipt.Lines)
        {
            paper.Line(item.Name, true);
            paper.Amount(
                $"{Quantity.Format(item.QuantityThousandths)} {item.Unit} x {Money.ToDecimal(item.UnitPrice)}",
                item.Gross
            );
            if (item.Discount != 0)
                paper.Amount("  Discount included", item.Discount);
            if (receipt.Buyer is not null && item.Net is { } net)
                paper.Amount("  Before tax", net);
        }
        paper.Rule();
        if (header.VatInvoice)
        {
            var tax = receipt.TaxSummary;
            paper.Amount("Net", tax.Net);
            paper.Amount("NHIL", tax.Nhil);
            paper.Amount("GETFund", tax.Getfund);
            if (tax.Covid != 0)
                paper.Amount("COVID", tax.Covid);
            paper.Amount("VAT", tax.Vat);
        }
        if (receipt.CashRounding != 0)
            paper.Amount("Cash rounding", receipt.CashRounding);
        paper.Amount("TOTAL  GHS", receipt.Total, true);
        foreach (var tender in receipt.Tenders)
        {
            paper.Amount(tender.Kind, tender.Amount);
            if (tender.Last4 is { } last)
                paper.Line($"  Card ending {last}");
            if (tender.Reference is { } reference)
                paper.Line($"  Ref {reference}");
        }
        if (!refund)
            paper.Amount("Change", receipt.Change, true);
        string? code = null;
        if (receipt.Fiscal is { ValueKind: JsonValueKind.Object } mark)
        {
            if (mark.TryGetProperty("sdcId", out var id) && mark.TryGetProperty("counter", out var counter))
                paper.Line($"E-VAT {id} #{counter}");
            if (mark.TryGetProperty("signature", out var signature))
                paper.Line(signature.GetString());
            if (mark.TryGetProperty("qr", out var qr))
                code = qr.GetString();
        }
        paper.Rule();
        paper.Line(receipt.Footer);
        var symbol = FiscalCode.Encode(code);
        if (symbol is null)
            paper.Line(code);
        var bytes = paper.Finish(symbol);
        return new(bytes, Convert.ToHexStringLower(SHA256.HashData(bytes)));
    }
}
