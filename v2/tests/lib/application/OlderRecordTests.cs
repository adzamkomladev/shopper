using System.Text.Json;
using System.Text.Json.Nodes;
using Shopper.Domain;
using Shopper.Domain.Receipts;
using Shopper.Domain.Sales;
using Shopper.Tests.Support;

namespace Shopper.Tests.Server;

/// <summary>Sales and receipts v1 kept before their shape grew open like any other.</summary>
public sealed class OlderRecordTests
{
    [Fact]
    public async Task A_sale_and_a_receipt_from_the_first_versions_still_open()
    {
        await using var database = await Database.CreateAsync();
        var row = await database.RowsAsync("SELECT payload::text FROM sale ORDER BY id LIMIT 1");
        var sale = JsonNode.Parse(Assert.Single(row))!.AsObject();
        var whole = SaleEvents.Stored(sale.ToJsonString());
        Assert.True(sale.Remove("discountApprovalId") | sale.Remove("customer"));
        foreach (var line in sale["lines"]!.AsArray())
            line!["tax"]!.AsObject().Remove("registered");
        Assert.Equal(whole.Total, SaleEvents.Stored(sale.ToJsonString()).Total);

        var receipt = JsonNode.Parse(await database.OneAsync("SELECT receipt::text FROM sale ORDER BY id LIMIT 1"))!.AsObject();
        var shown = StoredReceipts.Read(receipt.ToJsonString());
        foreach (var later in (string[])["kind", "refundOf", "buyer", "fiscal"])
            receipt.Remove(later);
        receipt["header"]!.AsObject().Remove("vatInvoice");
        foreach (var line in receipt["lines"]!.AsArray())
            line!.AsObject().Remove("net");
        Assert.Throws<JsonException>(() => receipt.Deserialize(DomainJson.Default.ReceiptDocument));
        var old = StoredReceipts.Read(receipt.ToJsonString());
        Assert.Equal(("sale", shown.Total, true), (old.Kind, old.Total, old.Header.VatInvoice));
        Assert.All(old.Lines, line => Assert.Null(line.Net));
    }
}
