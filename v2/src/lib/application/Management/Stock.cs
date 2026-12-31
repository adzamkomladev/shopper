using System.Text.Json;
using System.Text.Json.Nodes;
using Shopper.Application.Ledger;
using Shopper.Application.Sales;
using Shopper.Application.Stock;
using Shopper.Contracts;
using Shopper.Domain;
using Shopper.Domain.Audit;
using Shopper.Domain.Stock;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Management;

internal sealed partial record Desk
{
    private async Task<Section> StockAsync(CancellationToken ct)
    {
        var supplier = May("stock.write")
            ? await Db.QueryAsync(
                $"SELECT id,name FROM supplier WHERE org_id={Org} ORDER BY name,id",
                r => new DeskOption(r.GetGuid(0).ToString(), r.GetString(1)),
                ct
            )
            : [];
        var rows = await Db.QueryAsync(
            $"""
            SELECT p.id,b.id,p.name,p.sku,b.name,p.base_unit,m.quantity,m.revision,m.cost
            FROM product p JOIN branch b ON b.org_id=p.org_id
            CROSS JOIN LATERAL (
                SELECT coalesce(sum(quantity_thousandths),0)::bigint AS quantity,count(*)::text AS revision,
                    (array_agg(unit_cost ORDER BY occurred_at DESC,id DESC) FILTER(WHERE unit_cost IS NOT NULL))[1] AS cost
                FROM stock_movement WHERE org_id={Org} AND product_id=p.id AND branch_id=b.id
            ) m
            WHERE p.org_id={Org} AND p.archived_at IS NULL AND (cardinality({Branches})=0 OR b.id=ANY({Branches}))
              AND ({Target}::text IS NULL OR concat(b.id,'/',p.id)={Target})
              AND (p.name ILIKE {Pattern} OR p.sku ILIKE {Pattern} OR b.name ILIKE {Pattern})
            ORDER BY p.name,p.id,b.name,b.id LIMIT {Limit} OFFSET {Offset}
            """,
            r =>
            {
                var detail = $"{r.GetString(3)} · {r.GetString(4)}";
                var cost = r.Maybe<long>(8);
                var quantity = r.GetInt64(6);
                detail += $" · {CostNote(quantity, cost)} · Stock value {Money.Format(StockValue(quantity, cost))}";
                return new DeskRow(
                    $"{r.GetGuid(1)}/{r.GetGuid(0)}",
                    r.GetString(2),
                    detail,
                    $"{Quantity.Format(r.GetInt64(6))} {r.GetString(5)}",
                    r.GetString(7),
                    May("stock.write") ? StockActions(supplier) : []
                );
            },
            ct
        );
        return new(
            supplier.Count == 0 && May("stock.write")
                ? "Add a supplier before receiving goods. Sync all tills before counting."
                : "Sync all tills before counting. A late delivery adds to the count even if it was already on the shelf.",
            [],
            rows
        );
    }

    private static DeskAction[] StockActions(List<DeskOption> suppliers)
    {
        var quantity = new DeskField("quantity", "Quantity", Kind: "quantity");
        var reference = new DeskField("reference", "Reference");
        var actions = new List<DeskAction>();
        if (suppliers.Count > 0)
            actions.Add(
                new(
                    "receive",
                    "Receive",
                    [
                        Choice("supplier", "Supplier", [.. suppliers]),
                        quantity,
                        new("cost", "Unit cost", Kind: "money", Required: false),
                        reference,
                    ]
                )
            );
        actions.Add(new("count", "Count", [quantity, reference]));
        actions.Add(
            new(
                "adjust",
                "Adjust stock",
                [
                    quantity,
                    Choice(
                        "cause",
                        "Reason",
                        [new("damaged", "Damaged"), new("expired", "Expired"), new("theft", "Theft"), new("found", "Found")]
                    ),
                    reference,
                ],
                true
            )
        );
        return [.. actions];
    }

    private async Task MoveAsync(CommandScope scope, DeskEdit edit, CancellationToken ct)
    {
        var v = edit.Values;
        var ids = edit.Id.Split('/');
        var branch = Guid.Parse(ids[0]);
        var product = Guid.Parse(ids[1]);
        var at = IsoTime.Truncate(DateTimeOffset.UtcNow);
        var count = edit.Action == "count";
        var receipt = edit.Action == "receive";
        var kind =
            count ? "count"
            : receipt ? "receipt"
            : "adjustment";
        if (!Quantity.TryParse(v["quantity"], out var quantity) || (!count && quantity == 0))
            throw new RuleException("MALFORMED", "Enter the quantity to at most three decimal places.");
        var reason = v.GetValueOrDefault("cause");
        var supplier = receipt ? Guid.Parse(v["supplier"]) : (Guid?)null;
        long? cost = receipt && v["cost"] != "" ? Amount(v["cost"]) : null;
        var line = count ? new StockLine(product, quantity) : new StockLine(product, null, quantity);
        var document = new StockDocument(
            1,
            edit.RequestId,
            Actor,
            edit.RequestId,
            kind,
            [line],
            count ? at : null,
            receipt ? at : null,
            Reference: v["reference"]
        );
        var delta =
            kind == "adjustment"
                ? (reason == "found" ? quantity : -quantity)
                : (await StockChanges.CalculateAsync(scope, branch, document, at, false, ct)).Deltas[product];
        var payload = JsonSerializer.SerializeToNode(document, DomainJson.Default.StockDocument)!.AsObject();
        payload.Remove("sessionId");
        payload["supplierId"] = supplier?.ToString();
        if (cost != null)
            payload["lines"]![0]!["unitCost"] = cost.Value;
        if (kind == "adjustment")
            payload["lines"]![0]!["quantityThousandths"] = delta;
        scope.Context = scope.Context with { BranchId = branch };
        await Db.ExecuteAsync(
            $"""
            INSERT INTO stock_document(id,org_id,branch_id,actor_id,kind,occurred_at,content_hash,payload,supplier_id,cause)
            VALUES({edit.RequestId},{Org},{branch},{Actor},{kind},{at},{CanonicalJson.Hash(
                payload
            )},{payload},{supplier},{reason})
            """,
            ct
        );
        if (delta == 0)
            return;
        await Db.ExecuteAsync(
            $"""
            INSERT INTO stock_movement(org_id,branch_id,product_id,document_id,reason,quantity_thousandths,unit_cost,occurred_at)
            VALUES({Org},{branch},{product},{edit.RequestId},{kind},{delta},{cost},{at})
            """,
            ct
        );
        var unit = receipt
            ? cost ?? 0
            : (await DocumentRecords.UnitCostsAsync(scope, branch, [product], ct)).GetValueOrDefault(product);
        var value = Money.LineTotal(unit, delta);
        await Journal.PostAsync(
            scope,
            new JournalEntry("stock", edit.RequestId, at, branch, $"Stock {kind}"),
            [new("inventory", value), new(receipt ? "goods_received" : "shrinkage", -value)],
            ct
        );
        await StockAlerts.RefreshAsync(scope, branch, [product], ct);
    }
}
