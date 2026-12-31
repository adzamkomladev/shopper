using System.Text.Json;
using System.Text.Json.Nodes;

namespace Shopper.Domain.Receipts;

/// <summary>Reads every receipt version a shop still holds. They are shown as they were made, so only what is missing is added.</summary>
public static class StoredReceipts
{
    public static ReceiptDocument Read(string json)
    {
        var receipt = JsonNode.Parse(json)!.AsObject();
        // v1 had no refunds, v2 no buyer, v3 only registered shops and no net amounts, v4 no signature.
        receipt["kind"] ??= "sale";
        foreach (var later in (string[])["refundOf", "buyer", "fiscal"])
            receipt[later] ??= null;
        receipt["header"]!["vatInvoice"] ??= true;
        foreach (var line in receipt["lines"]!.AsArray())
            line!["net"] ??= null;
        return receipt.Deserialize(DomainJson.Default.ReceiptDocument)!;
    }
}
