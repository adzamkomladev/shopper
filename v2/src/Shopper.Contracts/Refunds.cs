using System.Text.Json;

namespace Shopper.Contracts;

public sealed record RefundUpload(Guid RequestId, string Proof, JsonElement Refund);

public sealed record AcceptedRefund(Guid Id, DateTimeOffset OccurredAt, long Total);

public sealed record RefundReply(Guid RequestId, AcceptedRefund? Accepted, Rejection? Rejected);
