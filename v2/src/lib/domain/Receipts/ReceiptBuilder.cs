using Shopper.Domain.Catalogue;
using Shopper.Domain.Customers;
using Shopper.Domain.Refunds;
using Shopper.Domain.Sales;

namespace Shopper.Domain.Receipts;

/// <summary>The names a receipt prints. Anything unknown falls back to its id, so a receipt can always be made.</summary>
public sealed record ReceiptNames(
    string? Org = null,
    string? Tin = null,
    string? Branch = null,
    string? Address = null,
    string? Device = null,
    string? Cashier = null,
    string? Footer = null,
    IReadOnlyDictionary<Guid, string>? TenderPhones = null
);

public static class ReceiptBuilder
{
    public static ReceiptDocument Build(SaleSnapshot sale, ReceiptNames names) =>
        Common(
            new Source(sale.OrgId, sale.BranchId, sale.DeviceId, sale.CashierId, sale.ReceiptNumber, sale.At),
            [.. sale.Lines.Select(l => (l.Name, l.BaseUnit, l.Tax))],
            sale.Totals,
            names
        ) with
        {
            SaleId = sale.Id,
            Buyer = BuyerOf(sale.Customer),
            CashRounding = sale.CashRounding,
            Total = sale.Total,
            Paid = sale.Paid,
            Change = sale.Change,
            Tenders = [.. sale.Tenders.Select(t => Tender(t, names))],
        };

    /// <summary>A refund's receipt, which for a VAT invoice is its credit note. It carries the id of the sale it returns.</summary>
    public static ReceiptDocument Build(
        RefundSnapshot refund,
        string? originalReceipt,
        SaleCustomer? customer,
        ReceiptNames names
    ) =>
        Common(
            new Source(refund.OrgId, refund.BranchId, refund.DeviceId, refund.CashierId, refund.CreditNoteNumber, refund.At),
            [.. refund.Lines.Select(l => (l.Name, l.BaseUnit, l.Tax))],
            refund.Totals,
            names
        ) with
        {
            SaleId = refund.OriginalSaleId,
            Kind = "refund",
            RefundOf = originalReceipt,
            Buyer = BuyerOf(customer),
            CashRounding = refund.CashRounding,
            Total = refund.Total,
            Tenders = [new ReceiptTender(refund.Tender.Kind, refund.Total, refund.Tender.Reference, null, null, null)],
        };

    private sealed record Source(Guid OrgId, Guid BranchId, Guid DeviceId, Guid CashierId, string? Number, DateTimeOffset At);

    private static ReceiptDocument Common(
        Source source,
        IReadOnlyList<(string Name, string Unit, TaxSnapshot Tax)> lines,
        SaleTotals totals,
        ReceiptNames names
    )
    {
        // Every line of one sale is dated the same day, so they agree on whether the shop was registered.
        var vatInvoice = lines.All(l => l.Tax.Registered);
        var discounts = Money.Sum(lines.Select(l => l.Tax.Discount));
        long BaseOf(string taxClass) => Money.Sum(lines.Where(l => l.Tax.TaxClass == taxClass).Select(l => l.Tax.Base));
        return new ReceiptDocument(
            5,
            Guid.Empty,
            new ReceiptHeader(
                names.Org ?? source.OrgId.ToString(),
                vatInvoice ? names.Tin : null,
                names.Branch ?? source.BranchId.ToString(),
                names.Address,
                names.Device ?? source.DeviceId.ToString(),
                names.Cashier ?? source.CashierId.ToString(),
                source.Number,
                source.At,
                Accra.Clock(source.At),
                "Africa/Accra",
                vatInvoice
            ),
            [.. lines.Select(l => Line(l.Name, l.Unit, l.Tax))],
            new ReceiptTax(
                totals.Base,
                totals.Nhil,
                totals.Getfund,
                totals.Covid,
                totals.Vat,
                BaseOf(TaxClasses.ZeroRated),
                BaseOf(TaxClasses.Exempt)
            ),
            Money.Add(totals.Gross, discounts),
            discounts,
            totals.Gross,
            names.Footer ?? "Thank you for shopping with us",
            null,
            "sale",
            null,
            null,
            0,
            0,
            0,
            0,
            []
        );
    }

    /// <summary>A VAT invoice names its buyer when they gave a TIN.</summary>
    private static ReceiptBuyer? BuyerOf(SaleCustomer? customer) =>
        customer?.Tin is { } tin ? new ReceiptBuyer(customer.LegalName, tin) : null;

    private static ReceiptLine Line(string name, string unit, TaxSnapshot tax) =>
        new(name, tax.QuantityThousandths, unit, tax.UnitPrice, tax.Discount, tax.Gross, tax.Base, tax.TaxClass);

    private static ReceiptTender Tender(SaleTender tender, ReceiptNames names)
    {
        var card = tender.Kind == TenderKinds.Card;
        var phone = tender.Kind == TenderKinds.Momo ? names.TenderPhones?.GetValueOrDefault(tender.Id) : null;
        return new ReceiptTender(
            tender.Kind,
            tender.Amount,
            tender.Reference,
            card ? tender.ApprovalCode : null,
            card ? tender.Last4 : null,
            phone is null ? null : $"******{phone[^4..]}"
        );
    }
}
