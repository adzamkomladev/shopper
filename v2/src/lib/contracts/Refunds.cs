using System.Text.Json;
using System.Text.Json.Serialization;

namespace Shopper.Contracts;

/// <param name="Restored">The server may have taken it once, before it was put back from an older backup.</param>
public sealed record RefundUpload(Guid RequestId, string Proof, JsonElement Refund, bool Restored = false)
    : RegisterUpload(Proof);

public sealed record AcceptedRefund(Guid Id, DateTimeOffset OccurredAt, long Total);

public sealed record RefundReply(
    Guid RequestId,
    // A v1 till reads a null beside the answer as no answer, and sends the refund again.
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] AcceptedRefund? Accepted = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Rejection? Rejected = null
);
