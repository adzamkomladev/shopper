using Shopper.Domain.Catalogue;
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
    public static ReceiptDocument Build(SaleSnapshot sale, ReceiptNames names)
    {
        var at = sale.At;
        // Every line of one sale is dated the same day, so they agree on whether the shop was registered.
        var vatInvoice = sale.Lines.All(l => l.Tax.Registered);
        var discounts = Money.Sum(sale.Lines.Select(l => l.Tax.Discount));
        long BaseOf(string taxClass) => Money.Sum(sale.Lines.Where(l => l.Tax.TaxClass == taxClass).Select(l => l.Tax.Base));
        return new ReceiptDocument(
            5,
            sale.Id,
            new ReceiptHeader(
                names.Org ?? sale.OrgId.ToString(),
                vatInvoice ? names.Tin : null,
                names.Branch ?? sale.BranchId.ToString(),
                names.Address,
                names.Device ?? sale.DeviceId.ToString(),
                names.Cashier ?? sale.CashierId.ToString(),
                sale.ReceiptNumber,
                at,
                Accra.Clock(at),
                "Africa/Accra",
                vatInvoice
            ),
            [.. sale.Lines.Select(Line)],
            new ReceiptTax(
                sale.Totals.Base,
                sale.Totals.Nhil,
                sale.Totals.Getfund,
                sale.Totals.Covid,
                sale.Totals.Vat,
                BaseOf(TaxClasses.ZeroRated),
                BaseOf(TaxClasses.Exempt)
            ),
            Money.Add(sale.Totals.Gross, discounts),
            discounts,
            sale.Totals.Gross,
            names.Footer ?? "Thank you for shopping with us",
            null,
            "sale",
            null,
            null,
            sale.CashRounding,
            sale.Total,
            sale.Paid,
            sale.Change,
            [.. sale.Tenders.Select(t => Tender(t, names))]
        );
    }

    private static ReceiptLine Line(SaleLine line) =>
        new(
            line.Name,
            line.Tax.QuantityThousandths,
            line.BaseUnit,
            line.Tax.UnitPrice,
            line.Tax.Discount,
            line.Tax.Gross,
            line.Tax.Base,
            line.Tax.TaxClass
        );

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
