using System.Text.Json;
using System.Text.Json.Nodes;
using Shopper.Domain;
using Shopper.Domain.Audit;
using Shopper.Domain.Ledger;
using Shopper.Domain.Receipts;
using Shopper.Domain.Sales;
using Shopper.Tests.Support;

namespace Shopper.Tests.Rules;

/// <summary>T02: the same trading day, sold through v2's rules, gives v1's records to the smallest unit.</summary>
public sealed class GoldenDayTests
{
    public static TheoryData<string> Names => [.. Golden.Sales.Select(s => s.Name)];

    [Theory]
    [MemberData(nameof(Names))]
    public void Selling_the_same_basket_gives_the_same_sale(string name)
    {
        var golden = Golden.Sales.Single(s => s.Name == name);
        var v1 = golden.Sale;
        var quote = Quoting.Basket(Golden.References, v1.BranchId, Golden.At, [.. v1.Lines.Select(Rebuilt)]);
        var settlement = SaleBuilder.Settle(quote, [.. v1.Tenders], golden.Rounding);
        var register = new Register(v1.OrgId, v1.StoreId, v1.BranchId, v1.DeviceId, v1.CashierId, v1.SessionId, v1.AppVersion);

        var sold = SaleBuilder
            .Build(v1.Id, register, quote, settlement, v1.Tenders, (v1.ReceiptNumber!, false), v1.DeviceTime, Golden.At)
            .Sale;

        // The hash covers every field v1 stored, so a single different pesewa or key fails here.
        Assert.Equal(golden.ContentHash, SaleEvents.ContentHash(sold));
        var names = new ReceiptNames(TenderPhones: sold.Tenders.ToDictionary(t => t.Id, _ => "0241234567"));
        Same(
            golden.Raw["tillReceipt"],
            JsonSerializer.SerializeToNode(ReceiptBuilder.Build(sold, names), DomainJson.Default.ReceiptDocument)
        );
        var expected = golden.Raw["journal"]!
            .AsArray()
            .Select(l => new Posting(l!["account"]!.GetValue<string>(), l["amount"]!.GetValue<long>()));
        Assert.Equal(
            expected.OrderBy(p => p.Account, StringComparer.Ordinal),
            SalePostings.Of(sold, new Dictionary<Guid, long>()).OrderBy(p => p.Account, StringComparer.Ordinal)
        );
    }

    /// <summary>v1's fixture figures, worked out by hand for its own golden test.</summary>
    [Fact]
    public void The_day_adds_up_to_v1s_published_totals()
    {
        var sales = Golden.Sales.Select(s => s.Sale).ToList();
        long Of(string kind) => sales.SelectMany(s => s.Tenders).Where(t => t.Kind == kind).Sum(t => t.Amount);
        var all = SaleTotals.Of(sales.Select(s => s.Lines).SelectMany(l => l).Select(l => l.Tax));
        Assert.Equal((1_973_400, 1_694_500, 34_861, 34_861, 209_176), (all.Gross, all.Base, all.Nhil, all.Getfund, all.Vat));
        Assert.Equal((1_200_000, 270_000, 702_000), (Of("cash"), Of("momo"), Of("card")));
        Assert.Equal((100, 198_500), (sales.Sum(s => s.CashRounding), sales.Sum(s => s.Change)));
    }

    [Fact]
    public void An_audit_row_hashes_as_v1_hashed_it()
    {
        foreach (var row in Golden.Data["audit"]!["sample"]!.AsArray())
        {
            string? Text(string key) => row![key]?.GetValue<string>();
            Guid? Id(string key) => Text(key) is { } id ? Guid.Parse(id) : null;
            var entry = new AuditEntry
            {
                Id = Id("id")!.Value,
                OrgId = Id("orgId")!.Value,
                ActorId = Id("actorId"),
                Role = Text("role"),
                DeviceId = Id("deviceId"),
                BranchId = Id("branchId"),
                ApproverId = Id("approverId"),
                Reason = Text("reason"),
                DeviceTime = Text("deviceTime") is { } time ? DateTimeOffset.Parse(time) : null,
                Entity = Text("entity"),
                EntityId = Id("entityId"),
                AppVersion = Text("appVersion")!,
                Command = Text("command")!,
                Payload = row!["payload"]!.DeepClone(),
                ChainSeq = row["chainSeq"]!.GetValue<long>(),
                PrevHash = Text("prevHash")!,
                CreatedAt = DateTimeOffset.Parse(Text("createdAt")!),
            };
            Assert.Equal(Text("hash"), entry.Hash());
        }
    }

    /// <summary>Only what the cashier did is kept from v1's line; its price, tax and quantity from a label are worked out again.</summary>
    private static DraftLine Rebuilt(SaleLine line)
    {
        var typed = new DraftLine(line.Id, line.ProductId, line.Tax.QuantityThousandths, line.Discount);
        if (line.Label is null)
            return typed;
        var barcodes = Golden.References.Products.Values.SelectMany(p =>
            p.Barcodes.Select(b => (b.Code, p.Id, b.QuantityThousandths))
        );
        var scanned = Scanning.Resolve(
            Golden.References,
            Golden.Labels,
            code => barcodes.Where(b => b.Code == code).Select(b => ((Guid, int)?)(b.Id, b.QuantityThousandths)).FirstOrDefault(),
            Golden.Id("branchId"),
            line.Label.Code,
            Golden.At
        );
        return scanned with { Id = line.Id, Discount = line.Discount };
    }

    private static void Same(JsonNode? expected, JsonNode? actual) =>
        Assert.Equal(CanonicalJson.Write(expected), CanonicalJson.Write(actual));
}
