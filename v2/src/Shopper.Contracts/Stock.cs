using System.Text.Json;
using System.Text.Json.Serialization;

namespace Shopper.Contracts;

public sealed record StockUpload(
    Guid RequestId,
    string Proof,
    JsonElement Document,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Restored = false
) : RegisterUpload(Proof);

public sealed record StockReply(
    Guid RequestId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] AcceptedStock? Accepted = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Rejection? Rejected = null
);

public sealed record AcceptedStock(
    Guid Id,
    string Kind,
    DateTimeOffset OccurredAt,
    List<StockChange> Lines,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid[]? SkippedProductIds = null
);

public sealed record StockChange(
    Guid ProductId,
    long Delta,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? Before = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? Counted = null
);
