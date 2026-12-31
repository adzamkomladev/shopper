using System.Text.Json.Nodes;
using Shopper.Application.Ledger;
using Shopper.Application.Sales;
using Shopper.Application.Stock;
using Shopper.Domain;
using Shopper.Domain.Audit;
using Shopper.Domain.Ledger;
using Shopper.Domain.Stock;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Management;

internal sealed partial record Desk
{
    private async Task PostTakeAsync(CommandScope scope, Guid id, Guid branch, CancellationToken ct)
    {
        var lines = await Db.QueryAsync(
            $"""
            SELECT product_id,counted_thousandths,counted_at FROM stock_take_line
            WHERE org_id={Org} AND take_id={id} ORDER BY id
            """,
            r => new
            {
                Product = r.GetGuid(0),
                Count = r.Maybe<long>(1),
                Time = r.Maybe<DateTimeOffset>(2),
            },
            ct
        );
        var left = lines.Count(l => l.Count == null);
        if (left > 0)
            throw new RuleException("MALFORMED", $"Finish the remaining {left} item(s) in Count sheets before posting.");
        var now = IsoTime.Truncate(DateTimeOffset.UtcNow);
        var count = new StockDocument(
            1,
            id,
            Actor,
            Guid.Empty,
            StockDocument.Count,
            [.. lines.Select(l => new StockLine(l.Product, l.Count))],
            now
        );
        var times = lines.Select(l => l.Time!.Value).ToArray();
        var changes = await StockChanges.CalculateAsync(scope, branch, count, now, false, ct, times);
        var products = lines.Select(l => l.Product).ToArray();
        var expected = lines.Select(l => checked(l.Count!.Value - changes.Deltas[l.Product])).ToArray();
        var payload = new JsonObject
        {
            ["lines"] = new JsonArray([
                .. lines.Select(l => new JsonObject
                {
                    ["productId"] = l.Product.ToString(),
                    ["countedThousandths"] = l.Count,
                    ["at"] = IsoTime.Format(l.Time!.Value),
                }),
            ]),
        };
        var request = new JsonObject
        {
            ["takeId"] = id.ToString(),
            ["lines"] = new JsonArray([
                .. lines.Select(l => new JsonObject { ["productId"] = l.Product.ToString(), ["countedThousandths"] = l.Count }),
            ]),
        };
        await Db.ExecuteAsync(
            $"""
            INSERT INTO stock_document(id,org_id,branch_id,actor_id,kind,occurred_at,content_hash,payload)
            VALUES({id},{Org},{branch},{Actor},'count',{now},{CanonicalJson.Hash(request)},{payload})
            """,
            ct
        );
        await Db.ExecuteAsync(
            $"""
            WITH counted AS (
              UPDATE stock_take_line l SET expected_thousandths=i.expected,updated_at=now()
              FROM unnest({products}::uuid[],{expected}::bigint[]) i(product,expected)
              WHERE l.org_id={Org} AND l.take_id={id} AND l.product_id=i.product
              RETURNING l.product_id,l.counted_thousandths-l.expected_thousandths AS delta,l.counted_at
            )
            INSERT INTO stock_movement(org_id,branch_id,product_id,document_id,reason,quantity_thousandths,occurred_at)
            SELECT {Org},{branch},product_id,{id},'count',delta,counted_at FROM counted WHERE delta<>0
            """,
            ct
        );
        var costs = await DocumentRecords.UnitCostsAsync(scope, branch, products, ct);
        var postings = new List<Posting>();
        foreach (var move in changes.Deltas)
        {
            if (move.Value == 0 || !costs.TryGetValue(move.Key, out var cost))
                continue;
            var value = Money.LineTotal(cost, move.Value);
            postings.Add(new("inventory", value));
            postings.Add(new("shrinkage", -value));
        }
        await Journal.PostAsync(scope, new JournalEntry("stock", id, now, branch, "Stocktake"), postings, ct);
        await StockAlerts.RefreshAsync(scope, branch, products, ct);
    }
}
