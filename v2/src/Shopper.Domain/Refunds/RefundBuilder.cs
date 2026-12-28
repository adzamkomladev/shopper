using System.Text.Json.Serialization;
using Shopper.Domain.Receipts;
using Shopper.Domain.Sales;

namespace Shopper.Domain.Refunds;

/// <summary>A sale as a refund sees it: what was sold, and what its earlier refunds already gave back.</summary>
/// <param name="Refunded">Quantity already returned, by sold line.</param>
/// <param name="CashRefunded">Paid back in cash before rounding. The next cash payout rounds on top of it.</param>
/// <param name="FinalSale">Whether each product is sold as final.</param>
public sealed record SoldSale(
    SaleSnapshot Sale,
    DateTimeOffset OccurredAt,
    ReceiptDocument? Receipt,
    IReadOnlyDictionary<Guid, long> Refunded,
    long CashRefunded,
    long AccountCredited,
    int PointsReturned,
    IReadOnlyDictionary<Guid, bool> FinalSale
)
{
    public long Left(SaleLine line) => line.Tax.QuantityThousandths - Refunded.GetValueOrDefault(line.Id);

    public bool Returnable(SaleLine line) => Left(line) > 0 && !FinalSale.GetValueOrDefault(line.ProductId);

    [JsonIgnore]
    public RefundState State
    {
        get
        {
            var points = Sale.Tenders.FirstOrDefault(t => t.Kind == TenderKinds.Loyalty);
            return new RefundState(
                Money.Sum(Sale.Tenders.Where(t => t.Kind == TenderKinds.Credit).Select(t => t.Amount)),
                AccountCredited,
                (int)(points?.Points ?? 0),
                points?.Amount ?? 0,
                PointsReturned
            );
        }
    }
}

/// <summary>When a return needs a manager: always, when the shop asks for one, and once the sale is too old.</summary>
public sealed record RefundPolicy(int WindowDays = 30, bool AlwaysAsk = false)
{
    public bool NeedsManager(SoldSale sold, DateTimeOffset at) => AlwaysAsk || at > sold.OccurredAt.AddDays(WindowDays);
}

public sealed record ReturnedLine(Guid LineId, long QuantityThousandths);

/// <summary>Who refunds, where and when.</summary>
public sealed record RefundStamp(
    Guid Id,
    Guid OrgId,
    Guid DeviceId,
    Guid StoreId,
    Guid BranchId,
    Guid CashierId,
    Guid SessionId,
    string AppVersion,
    DateTimeOffset DeviceTime,
    long ClockOffsetMs,
    string? CreditNoteNumber
);

public static class RefundBuilder
{
    /// <summary>
    /// Prices what comes back from what was sold. What the sale put on account goes back there first, then redeemed points,
    /// and only the rest is paid out.
    /// </summary>
    public static RefundEvent Build(
        SoldSale sold,
        IReadOnlyList<ReturnedLine> returned,
        RefundTender tender,
        string reason,
        Guid? approverId,
        RefundStamp stamp,
        string rounding
    )
    {
        if (returned.Count == 0)
            throw new RuleException("REFUND_EMPTY", "Choose what is coming back.");
        if (reason.Trim() is not { Length: > 0 and <= RefundEvents.LongestReason } why)
            throw new RuleException("REASON_REQUIRED", "Say why it is coming back.");
        if (!RefundEvents.IsValid(tender))
            throw new RuleException("TENDER_INVALID", "Enter the reference on the card machine's refund slip.");
        if (returned.DistinctBy(r => r.LineId).Count() != returned.Count)
            throw new RuleException("QUANTITY_INVALID", "Each line can come back once per refund.");
        var lines = returned.Select(r => Line(sold, r)).ToList();
        var totals = SaleTotals.Of(lines.Select(l => l.Tax));
        var share = RefundShares.Allocate(totals.Gross, sold.State);
        var gross = Money.Subtract(Money.Subtract(totals.Gross, share.Account), share.PointsValue);
        var (total, cashRounding) = RefundShares.Payout(tender.Kind, sold.CashRefunded, gross, rounding);
        return new RefundEvent(
            RefundEvent.Version,
            RefundEvent.Recorded,
            new RefundSnapshot(
                stamp.Id,
                stamp.OrgId,
                stamp.DeviceId,
                stamp.StoreId,
                stamp.BranchId,
                stamp.CashierId,
                stamp.SessionId,
                stamp.AppVersion,
                stamp.DeviceTime,
                stamp.ClockOffsetMs,
                sold.Sale.Id,
                stamp.CreditNoteNumber,
                why,
                approverId,
                null,
                lines,
                totals,
                cashRounding,
                total,
                share.Account,
                share.Points,
                share.PointsValue,
                tender
            )
        );
    }

    private static RefundLine Line(SoldSale sold, ReturnedLine returned)
    {
        var line = sold.Sale.Lines.FirstOrDefault(l => l.Id == returned.LineId)
            ?? throw new RuleException("LINE_UNKNOWN", "That line is not on the sale.");
        if (sold.FinalSale.GetValueOrDefault(line.ProductId))
            throw new RuleException("FINAL_SALE", $"{line.Name} is a final sale and cannot be returned.");
        if (returned.QuantityThousandths <= 0)
            throw new RuleException("QUANTITY_INVALID", "Return at least some of it.");
        var before = sold.Refunded.GetValueOrDefault(line.Id);
        var tax = RefundShares.Tax(line.Tax, before, checked(before + returned.QuantityThousandths));
        return new RefundLine(Guid.CreateVersion7(), line.Id, line.ProductId, line.Name, line.BaseUnit, tax);
    }
}
