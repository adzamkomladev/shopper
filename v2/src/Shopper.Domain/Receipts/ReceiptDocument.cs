using System.Text.Json;

namespace Shopper.Domain.Receipts;

/// <summary>The receipt as data (v5). Every surface renders this; nothing recomputes a stored receipt.</summary>
public sealed record ReceiptDocument(
    int V,
    Guid SaleId,
    ReceiptHeader Header,
    IReadOnlyList<ReceiptLine> Lines,
    ReceiptTax TaxSummary,
    long Subtotal,
    long DiscountTotal,
    long Gross,
    string Footer,
    JsonElement? Fiscal,
    string Kind,
    string? RefundOf,
    ReceiptBuyer? Buyer,
    long CashRounding,
    long Total,
    long Paid,
    long Change,
    IReadOnlyList<ReceiptTender> Tenders
);

public sealed record ReceiptHeader(
    string Org,
    string? Tin,
    string Branch,
    string? Address,
    string Device,
    string Cashier,
    string? ReceiptNumber,
    DateTimeOffset UtcTime,
    string AccraTime,
    string TimeZone,
    bool VatInvoice
);

public sealed record ReceiptLine(
    string Name,
    long QuantityThousandths,
    string Unit,
    long UnitPrice,
    long Discount,
    long Gross,
    long? Net,
    string TaxClass
);

public sealed record ReceiptTax(long Net, long Nhil, long Getfund, long Covid, long Vat, long ZeroRatedBase, long ExemptBase);

public sealed record ReceiptBuyer(string Name, string Tin);

public sealed record ReceiptTender(
    string Kind,
    long Amount,
    string? Reference,
    string? ApprovalCode,
    string? Last4,
    string? Phone
);
