namespace Shopper.Contracts;

public sealed record ReceiptFile(Guid SaleId, int Size, string Sha256);

public sealed record ReceiptGrant(
    Guid AssetId,
    Guid SaleId,
    string? Url = null,
    string? Method = null,
    Dictionary<string, string>? Headers = null,
    long? ExpiresAt = null,
    bool Linked = false
);

public sealed record ReceiptLink(Guid AssetId, Guid SaleId);
