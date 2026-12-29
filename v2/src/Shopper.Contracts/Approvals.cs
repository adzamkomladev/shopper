namespace Shopper.Contracts;

public sealed record ApprovalAsk(
    string Kind,
    long Amount,
    string Reason,
    Guid? SaleId = null,
    string? ReceiptNumber = null,
    Guid? Id = null
);

public sealed record ApprovalAnswer(string Decision, string? Reason = null);

public sealed record ApprovalSubject(long Amount, string? Reason, Guid? SaleId, string? ReceiptNumber);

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
);

public sealed record ApprovalList(List<ApprovalView> Approvals);
