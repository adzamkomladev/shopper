using System.Text.Json.Nodes;

namespace Shopper.Domain.Receipts;

/// <summary>The part of a receipt a fiscal submission carries. The same receipt always gives the same document.</summary>
public static class FiscalInvoice
{
    public static JsonObject Of(ReceiptDocument receipt) =>
        new()
        {
            ["type"] = receipt.Kind == "refund" ? "credit_note" : "invoice",
            ["invoiceNumber"] = receipt.Header.ReceiptNumber,
            ["originalInvoiceNumber"] = receipt.RefundOf,
            ["issuedAt"] = IsoTime.Format(receipt.Header.UtcTime),
            ["seller"] = new JsonObject { ["name"] = receipt.Header.Org, ["tin"] = receipt.Header.Tin },
            ["buyer"] = receipt.Buyer is { } buyer ? new JsonObject { ["name"] = buyer.Name, ["tin"] = buyer.Tin } : null,
            ["lines"] = new JsonArray([
                .. receipt.Lines.Select(l => new JsonObject
                {
                    ["name"] = l.Name,
                    ["quantityThousandths"] = l.QuantityThousandths,
                    ["unitPrice"] = l.UnitPrice,
                    ["taxClass"] = l.TaxClass,
                    ["gross"] = l.Gross,
                    ["net"] = l.Net,
                }),
            ]),
            ["totals"] = new JsonObject
            {
                ["net"] = receipt.TaxSummary.Net,
                ["nhil"] = receipt.TaxSummary.Nhil,
                ["getfund"] = receipt.TaxSummary.Getfund,
                ["covid"] = receipt.TaxSummary.Covid,
                ["vat"] = receipt.TaxSummary.Vat,
                ["total"] = receipt.Total,
            },
        };
}
