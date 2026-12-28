using System.Text.Json;
using System.Text.Json.Nodes;
using Shopper.Domain.Audit;

namespace Shopper.Domain.Sales;

/// <summary>Reads every sale event version still held by a till, and hashes a sale the way v1 did.</summary>
public static class SaleEvents
{
    private const int Oldest = 4;

    public static SaleEvent Decode(JsonElement raw)
    {
        try
        {
            var record = JsonObject.Create(raw) ?? throw Unsupported();
            var version = record["v"]?.GetValue<int>() ?? 0;
            if (version is < Oldest or > SaleEvent.Version || record["type"]?.GetValue<string>() != SaleEvent.Recorded)
                throw Unsupported();
            for (var from = version; from < SaleEvent.Version; from++)
                Upcast(record, from);
            var decoded = record.Deserialize(DomainJson.Default.SaleEvent) ?? throw Unsupported();
            return SaleShape.IsValid(decoded.Sale) ? decoded : throw new FormatException();
        }
        catch (Exception malformed) when (malformed is JsonException or InvalidOperationException or FormatException)
        {
            throw new RuleException("INVALID_EVENT", "Invalid sale snapshot");
        }
    }

    /// <summary>A sale as it was kept, without its version. Every later part is only added where it is missing.</summary>
    public static SaleSnapshot Stored(string sale)
    {
        using var kept = JsonDocument.Parse($$"""{"v":{{Oldest}},"type":"{{SaleEvent.Recorded}}","sale":{{sale}}}""");
        return Decode(kept.RootElement).Sale;
    }

    /// <summary>A sale without a remote discount approval hashes as it did before v7, so an older one replays as itself.</summary>
    public static string ContentHash(SaleSnapshot sale)
    {
        var node = JsonSerializer.SerializeToNode(sale, DomainJson.Default.SaleSnapshot)!.AsObject();
        if (sale.DiscountApprovalId is null)
            node.Remove("discountApprovalId");
        return CanonicalJson.Hash(node);
    }

    private static void Upcast(JsonObject record, int from)
    {
        record["v"] = from + 1;
        var sale = record["sale"] as JsonObject ?? throw new FormatException();
        // v4 had no customer, v5 lines no registration flag, v6 no remote discount approval.
        if (from == 4)
            sale["customer"] ??= null;
        if (from == 5)
            foreach (var line in sale["lines"] as JsonArray ?? [])
                if (line?["tax"] is JsonObject tax)
                    tax["registered"] ??= true;
        if (from == 6)
            sale["discountApprovalId"] ??= null;
    }

    private static RuleException Unsupported() => new("UNSUPPORTED_EVENT_VERSION", "Unsupported sale event version");
}
