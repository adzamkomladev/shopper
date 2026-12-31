using System.Text.Json.Serialization;
using Shopper.Domain.Customers;

namespace Shopper.Domain.Sales;

/// <summary>What a register uploads for one sale. Tills in the field speak this shape: change it with a version and an upcaster.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SaleEvent(int V, string Type, SaleSnapshot Sale)
{
    public const int Version = 7;
    public const string Recorded = "sale.recorded";
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SaleSnapshot(
    Guid Id,
    Guid LocalId,
    Guid OrgId,
    Guid DeviceId,
    Guid StoreId,
    Guid BranchId,
    Guid CashierId,
    Guid SessionId,
    string AppVersion,
    DateTimeOffset DeviceTime,
    string? ReceiptNumber,
    bool ReceiptOverflow,
    long ClockOffsetMs,
    IReadOnlyList<SaleLine> Lines,
    SaleTotals Totals,
    long CashRounding,
    long Total,
    long Change,
    long Paid,
    SaleCustomer? Customer,
    Guid? DiscountApprovalId,
    IReadOnlyList<SaleTender> Tenders
)
{
    /// <summary>Server time of the sale as the register knew it.</summary>
    [JsonIgnore]
    public DateTimeOffset At => DeviceTime.AddMilliseconds(-ClockOffsetMs);
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SaleLine(
    Guid Id,
    Guid ProductId,
    Guid PriceId,
    string Sku,
    string Name,
    string BaseUnit,
    TaxSnapshot Tax,
    long Discount,
    PriceOverride? Override,
    LineLabel? Label
);

/// <summary>A changed unit price: what it replaced, why, and who approved it (null when the cashier held the grant).</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record PriceOverride(long ListPrice, string Reason, Guid? ApproverId);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record LineLabel(
    string Kind,
    string Code,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? OriginalPriceId = null
);

public static class LabelKinds
{
    public const string Weight = "weight";
    public const string Price = "price";
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SaleTotals(long Base, long Vat, long Nhil, long Getfund, long Covid, long Gross, long RoundingAdjustment)
{
    public static readonly SaleTotals Zero = new(0, 0, 0, 0, 0, 0, 0);

    [JsonIgnore]
    public long Levies => Money.Sum([Vat, Nhil, Getfund, Covid]);

    public static SaleTotals Of(IEnumerable<TaxSnapshot> lines) =>
        lines.Aggregate(Zero, (sum, line) =>
            new SaleTotals(
                Money.Add(sum.Base, line.Base),
                Money.Add(sum.Vat, line.Vat),
                Money.Add(sum.Nhil, line.Nhil),
                Money.Add(sum.Getfund, line.Getfund),
                Money.Add(sum.Covid, line.Covid),
                Money.Add(sum.Gross, line.Gross),
                Money.Add(sum.RoundingAdjustment, line.RoundingAdjustment)
            )
        );
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SaleTender(
    Guid Id,
    string Kind,
    long Amount,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Reference = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ApprovalCode = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Last4 = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Network = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? Points = null
);

public static class TenderKinds
{
    public const string Cash = "cash";
    public const string Momo = "momo";
    public const string Card = "card";
    public const string Credit = "credit";
    public const string Loyalty = "loyalty";
}
