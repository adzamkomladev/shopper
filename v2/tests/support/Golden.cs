using System.Text.Json;
using System.Text.Json.Nodes;
using Shopper.Domain;
using Shopper.Domain.Catalogue;
using Shopper.Domain.Sales;

namespace Shopper.Tests.Support;

public sealed record GoldenSale(string Name, string Rounding, JsonElement Event, JsonNode Raw)
{
    public SaleSnapshot Sale { get; } = SaleEvents.Decode(Event).Sale;
    public string ContentHash => Raw["contentHash"]!.GetValue<string>();
}

/// <summary>One trading day recorded from v1's own code: the events, hashes, receipts and journal entries v2 must repeat.</summary>
public static class Golden
{
    public static readonly string Folder = Path.Combine(AppContext.BaseDirectory, "fixtures", "v1");
    public static readonly JsonNode Data = JsonNode.Parse(File.ReadAllText(Path.Combine(Folder, "golden.json")))!;

    public static readonly DateTimeOffset At = DateTimeOffset.Parse(Data["at"]!.GetValue<string>());
    public static readonly string Proof = Data["session"]!["proof"]!.GetValue<string>();

    public static readonly IReadOnlyList<GoldenSale> Sales =
    [
        .. Data["sales"]!
            .AsArray()
            .Select(s => new GoldenSale(
                s!["name"]!.GetValue<string>(),
                s["rounding"]!.GetValue<string>(),
                s["event"].Deserialize<JsonElement>(),
                s
            )),
    ];

    /// <summary>The till uploaded all but the last sale: that one was still queued when the fixture was taken.</summary>
    public static IEnumerable<GoldenSale> Uploaded => Sales.SkipLast(1);

    public static Guid Id(string name) => Guid.Parse(Data["identity"]![name]!.GetValue<string>());

    public static readonly IReadOnlyList<LabelMapping> Labels =
    [
        .. Data["references"]!["barcodeMappings"]!.AsArray().Select(m => m.Deserialize(DomainJson.Default.LabelMapping)!),
    ];

    public static readonly References References = Read(Data["references"]!);

    private static References Read(JsonNode refs)
    {
        var products = refs["products"]!
            .AsArray()
            .Select(p =>
            {
                var product = p!.DeepClone().AsObject();
                product["finalSale"] ??= false;
                return product.Deserialize(DomainJson.Default.Product)!;
            });
        return new References(
            products.ToDictionary(p => p.Id),
            refs["prices"]!.AsArray().Select(p => p.Deserialize(DomainJson.Default.Price)!).ToLookup(p => p.ProductId),
            [.. refs["taxRules"]!.AsArray().Select(r => r.Deserialize(DomainJson.Default.TaxRule)!)],
            new OrgSettings(Id("orgId"), "10p", PriceModes.Inclusive, new DateOnly(2020, 1, 1), null)
        );
    }
}
