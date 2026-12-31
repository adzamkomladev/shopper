using System.Text.Json;
using Shopper.Domain.Catalogue;
using Shopper.Domain.Customers;

namespace Shopper.Contracts;

public sealed record SessionProof(Guid SessionId, string Proof) : RegisterUpload(Proof);

public sealed record PushRequest(
    Guid RequestId,
    int Protocol,
    IReadOnlyList<JsonElement> Events,
    IReadOnlyList<SessionProof> Proofs,
    int ReceiptLastUsed = 0
);

public sealed record AcceptedSale(Guid LocalId, string Sequence, DateTimeOffset OccurredAt);

public sealed record RejectedSale(Guid LocalId, string Code, string Message);

public sealed record PushResponse(
    Guid RequestId,
    IReadOnlyList<AcceptedSale> Accepted,
    IReadOnlyList<RejectedSale> Rejected,
    ReceiptAllocation Receipts
);

/// <summary>One row of a store's change feed. Sequences travel as text: they outgrow a JavaScript number.</summary>
public sealed record Change(string Seq, Guid Id, string Entity, Guid EntityId, string Op, int V, JsonElement Payload);

/// <summary>A page of changes, or a request to start again from a snapshot.</summary>
public sealed record PullResponse(
    string Head,
    bool Snapshot = false,
    IReadOnlyList<Change>? Changes = null,
    string? Cursor = null,
    bool HasMore = false
);

public sealed record SnapshotResponse(int V, Guid OrgId, Guid StoreId, string Cursor, SnapshotReference Reference);

public sealed record SnapshotReference(
    IReadOnlyList<Product> Products,
    IReadOnlyList<Price> Prices,
    IReadOnlyList<TaxRule> TaxRules,
    IReadOnlyList<LabelMapping> BarcodeMappings,
    OrgSettings Settings,
    IReadOnlyList<Customer> Customers
);

/// <summary>The papers a till still holds as provisional, asked about when a snapshot skips the feed rows that signed them.</summary>
public sealed record SignaturesRequest(IReadOnlyList<Guid> SaleIds, IReadOnlyList<Guid> RefundIds)
{
    /// <summary>Sales, and as many refunds, that one request may name.</summary>
    public const int Most = 500;
}

/// <summary>Each mark exactly as the feed would have carried it.</summary>
public sealed record SignaturesReply(IReadOnlyList<JsonElement> Signatures);

/// <summary>What the live connection says: this store's topic moved to this head. The receiver pulls; the message carries no data.</summary>
public sealed record StoreSignal(Guid StoreId, string Topic, long Head);

/// <summary>A price change from the native till, made by the person signed in there.</summary>
public sealed record SetPriceRequest(
    long Amount,
    string Reason,
    bool ThisBranchOnly = false,
    DateTimeOffset? ValidFrom = null,
    string? ExpectedVersion = null
);

public sealed record SetPriceResponse(Price Price, long? PreviousAmount);

/// <summary>What a price request must look like, stated once for both clients.</summary>
public static class PriceRules
{
    /// <summary>GHS 1,000,000. A typed barcode in the price box is refused, not sold at.</summary>
    public const long Highest = 1_000_000 * Domain.Money.Cedi;

    public const int LongestReason = 500;

    public static string? Refuse(SetPriceRequest request) =>
        request switch
        {
            { Amount: <= 0 } => "Enter a price above zero.",
            { Amount: > Highest } => "That price is too high. Check the amount.",
            _ when request.Amount % Domain.Money.Pesewa != 0 => "Prices go down to the pesewa, for example 12.50.",
            _ when string.IsNullOrWhiteSpace(request.Reason) => "Say why the price changed.",
            { Reason.Length: > LongestReason } => $"Keep the reason under {LongestReason} characters.",
            _ => null,
        };
}
