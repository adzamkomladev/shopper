using Shopper.Domain;
using Shopper.Domain.Refunds;

namespace Shopper.Contracts;

public sealed record ApprovalAsk(
    string Kind,
    long Amount,
    string Reason,
    Guid? SaleId = null,
    string? ReceiptNumber = null,
    Guid? Id = null,
    ReturnGoods? Goods = null
);

public sealed record ApprovalAnswer(string Decision, string? Reason = null);

public sealed record ApprovalSubject(long Amount, string? Reason, Guid? SaleId, string? ReceiptNumber, ReturnGoods? Goods = null);

public sealed record ReturnItem(Guid Id, string Name, string Unit, long Quantity);

/// <summary>V1 decisions only carried the sale and gross. Both v2 tills also bind the goods and payout method.</summary>
public sealed record ReturnGoods(string Method, IReadOnlyList<ReturnItem> Lines)
{
    public static ReturnGoods Of(RefundSnapshot refund) =>
        new(
            refund.Tender.Kind,
            [
                .. refund
                    .Lines.OrderBy(l => l.OriginalLineId)
                    .Select(l => new ReturnItem(l.OriginalLineId, l.Name, l.BaseUnit, l.Tax.QuantityThousandths)),
            ]
        );

    public bool Equals(ReturnGoods? other) => other is not null && Method == other.Method && Lines.SequenceEqual(other.Lines);

    public override int GetHashCode() => HashCode.Combine(Method, Lines.Count);
}

public sealed record ApprovalView(
    Guid Id,
    string Kind,
    Guid BranchId,
    Guid DeviceId,
    Guid RequestedBy,
    ApprovalSubject Subject,
    string Status,
    Guid? DecidedBy,
    DateTimeOffset? DecidedAt,
    string? DeclineReason,
    DateTimeOffset ExpiresAt
)
{
    /// <summary>A decision is for the original sale and gross amount, before cash rounding or credit recovery.</summary>
    public RefundEvent Authorize(RefundEvent request)
    {
        var refund = request.Refund;
        if (
            Kind != "refund"
            || Status != "approved"
            || DecidedBy is not { } manager
            || (DeviceId, BranchId, RequestedBy) != (refund.DeviceId, refund.BranchId, refund.CashierId)
            || Subject.SaleId != refund.OriginalSaleId
            || Subject.Amount != refund.Totals.Gross
            || Subject.Reason != refund.Reason
            || (Subject.Goods is not null && Subject.Goods != ReturnGoods.Of(refund))
        )
            throw new RuleException("APPROVAL", "There is no approval for this return. Ask the manager again.");
        return request with { Refund = refund with { ApprovalId = Id, ApproverId = manager } };
    }
}

public sealed record ApprovalList(List<ApprovalView> Approvals);
