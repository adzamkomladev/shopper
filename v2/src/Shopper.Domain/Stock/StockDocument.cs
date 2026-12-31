using System.Text.Json;
using System.Text.Json.Serialization;

namespace Shopper.Domain.Stock;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record StockLine(
    Guid ProductId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? CountedThousandths = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? QuantityThousandths = null
);

/// <summary>What v1 keeps in stock_document.payload. A count is an absolute quantity, a receipt adds to stock.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record StockDocument(
    int V,
    Guid Id,
    Guid ActorId,
    Guid SessionId,
    string Kind,
    IReadOnlyList<StockLine> Lines,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? CountedAt = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? ReceivedAt = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Supplier = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Reference = null
)
{
    public const string Count = "count";
    public const string Receipt = "receipt";
    public const int MaxLines = 500;

    public static StockDocument Decode(JsonElement raw)
    {
        try
        {
            var document = raw.Deserialize(DomainJson.Default.StockDocument) ?? throw Invalid();
            document.Validate();
            return document;
        }
        catch (JsonException)
        {
            throw Invalid();
        }
    }

    public void Validate()
    {
        if (
            V != 1
            || Id.Version != 7
            || ActorId.Version != 7
            || SessionId.Version != 7
            || Lines.Count is 0 or > MaxLines
            || Lines.Any(l => l is null || l.ProductId.Version != 7)
            || Lines.DistinctBy(l => l.ProductId).Count() != Lines.Count
        )
            throw Invalid();
        var valid = Kind switch
        {
            Count => CountedAt is not null
                && ReceivedAt is null
                && Supplier is null
                && Reference is null
                && Lines.All(l => l is { CountedThousandths: >= 0 and <= Money.Max, QuantityThousandths: null }),
            Receipt => ReceivedAt is not null
                && CountedAt is null
                && Text(Supplier)
                && Text(Reference)
                && Lines.All(l => l is { QuantityThousandths: > 0 and <= Money.Max, CountedThousandths: null }),
            _ => false,
        };
        if (!valid)
            throw Invalid();
    }

    private static bool Text(string? text) => text is null || text.Trim().Length is > 0 and <= 200;

    private static RuleException Invalid() =>
        new("INVALID_DOCUMENT", "Use one line per product and a valid quantity on every line.");
}
