using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Shopper.Domain.Audit;
using Shopper.Domain.Receipts;
using Shopper.Domain.Sales;

namespace Shopper.Domain.Refunds;

/// <summary>What a register uploads for one refund. Versioned like a sale: v1 tills still hold older ones.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record RefundEvent(int V, string Type, RefundSnapshot Refund)
{
    public const int Version = 4;
    public const string Recorded = "refund.recorded";
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record RefundSnapshot(
    Guid Id,
    Guid OrgId,
    Guid DeviceId,
    Guid StoreId,
    Guid BranchId,
    Guid CashierId,
    Guid SessionId,
    string AppVersion,
    DateTimeOffset DeviceTime,
    long ClockOffsetMs,
    Guid OriginalSaleId,
    string? CreditNoteNumber,
    string Reason,
    Guid? ApproverId,
    Guid? ApprovalId,
    IReadOnlyList<RefundLine> Lines,
    SaleTotals Totals,
    long CashRounding,
    long Total,
    long AccountCredit,
    int PointsReturned,
    long PointsValue,
    RefundTender Tender
)
{
    [JsonIgnore]
    public DateTimeOffset At => DeviceTime.AddMilliseconds(-ClockOffsetMs);
}

/// <summary>One returned line. Its tax is this refund's share of the sold line's tax.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record RefundLine(Guid Id, Guid OriginalLineId, Guid ProductId, string Name, string BaseUnit, TaxSnapshot Tax);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record RefundTender(
    string Kind,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Reference = null
);

public static class RefundEvents
{
    public const int LongestReason = 500;

    public static RefundEvent Decode(JsonElement raw)
    {
        try
        {
            var record = JsonObject.Create(raw) ?? throw Unsupported();
            var version = record["v"]?.GetValue<int>() ?? 0;
            if (version is < 1 or > RefundEvent.Version || record["type"]?.GetValue<string>() != RefundEvent.Recorded)
                throw Unsupported();
            for (var from = version; from < RefundEvent.Version; from++)
                Upcast(record, from);
            var decoded = record.Deserialize(DomainJson.Default.RefundEvent) ?? throw Unsupported();
            return IsValid(decoded.Refund) ? decoded : throw new FormatException();
        }
        catch (Exception malformed) when (malformed is JsonException or InvalidOperationException or FormatException)
        {
            throw new RuleException("INVALID_EVENT", "Invalid refund");
        }
    }

    /// <summary>A refund without a remote approval hashes as it did before v4, so an older one replays as itself.</summary>
    public static string ContentHash(RefundSnapshot refund)
    {
        var node = JsonSerializer.SerializeToNode(refund, DomainJson.Default.RefundSnapshot)!.AsObject();
        if (refund.ApprovalId is null)
            node.Remove("approvalId");
        return CanonicalJson.Hash(node);
    }

    private static bool IsValid(RefundSnapshot refund) =>
        refund is { AppVersion.Length: > 0, Lines.Count: > 0, Total: >= 0, AccountCredit: >= 0 }
        && refund is { PointsReturned: >= 0, PointsValue: >= 0, Reason.Length: <= LongestReason }
        && refund.Reason.Trim() != ""
        && (refund.CreditNoteNumber is null || ReceiptNumber.IsValid(refund.CreditNoteNumber))
        && refund.Lines.All(l => l is { Tax.QuantityThousandths: > 0 })
        && IsValid(refund.Tender);

    /// <summary>Cash needs nothing more. A card or MoMo refund names the slip or payment it can be traced by.</summary>
    internal static bool IsValid(RefundTender tender) =>
        tender switch
        {
            { Kind: TenderKinds.Cash, Reference: null } => true,
            { Kind: TenderKinds.Card or TenderKinds.Momo, Reference: { Length: <= 100 } reference } => reference.Trim() != "",
            _ => false,
        };

    private static void Upcast(JsonObject record, int from)
    {
        record["v"] = from + 1;
        var refund = record["refund"] as JsonObject ?? throw new FormatException();
        // v1 paid everything out in its tender, v2 had no credit note number or registration flag, v3 no remote approval.
        if (from == 1)
            foreach (var part in (string[])["accountCredit", "pointsReturned", "pointsValue"])
                refund[part] ??= 0;
        if (from == 2)
        {
            refund["creditNoteNumber"] ??= null;
            foreach (var line in refund["lines"] as JsonArray ?? [])
                if (line?["tax"] is JsonObject tax)
                    tax["registered"] ??= true;
        }
        if (from == 3)
            refund["approvalId"] ??= null;
    }

    private static RuleException Unsupported() => new("UNSUPPORTED_EVENT_VERSION", "Unsupported refund event version");
}
