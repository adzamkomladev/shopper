using System.Text.Json;
using System.Text.Json.Serialization;

namespace Shopper.Contracts;

public sealed record ShiftUpload(Guid RequestId, string Proof, JsonElement Shift) : RegisterUpload(Proof);

public sealed record ShiftReply(
    Guid RequestId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] AcceptedShift? Accepted = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Rejection? Rejected = null
);

public sealed record AcceptedShift(Guid Id, DateTimeOffset ClosedAt);
