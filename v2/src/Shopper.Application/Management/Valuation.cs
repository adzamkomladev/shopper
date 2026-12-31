using Shopper.Contracts;
using Shopper.Domain;
using Shopper.Persistence;

namespace Shopper.Application.Management;

internal sealed partial record Desk
{
    private async Task<Section> ValuationAsync(CancellationToken ct)
    {
        var lines = await Db.QueryAsync(
            $"""
            SELECT p.name,p.sku,p.base_unit,b.name,p.archived_at IS NOT NULL,sum(m.quantity_thousandths)::bigint,
              (array_agg(m.unit_cost ORDER BY m.occurred_at DESC,m.id DESC) FILTER(WHERE m.unit_cost IS NOT NULL))[1]
            FROM stock_movement m JOIN branch b ON b.org_id=m.org_id AND b.id=m.branch_id
            JOIN product p ON p.org_id=m.org_id AND p.id=m.product_id
            WHERE m.org_id={Org} AND (cardinality({Branches})=0 OR m.branch_id=ANY({Branches}))
              AND (p.name ILIKE {Pattern} OR p.sku ILIKE {Pattern} OR b.name ILIKE {Pattern})
            GROUP BY p.id,b.id HAVING sum(m.quantity_thousandths)<>0
            ORDER BY b.name,b.id,p.name,p.id
            """,
            r =>
                (
                    Name: r.GetString(0),
                    Sku: r.GetString(1),
                    Unit: r.GetString(2),
                    Branch: r.GetString(3),
                    Archived: r.GetBoolean(4),
                    Quantity: r.GetInt64(5),
                    Cost: r.Maybe<long>(6)
                ),
            ct
        );
        // Keep v1's sub-pesewa precision until after summing all the lines, including other pages.
        var total = Money.Sum(lines.Select(line => StockValue(line.Quantity, line.Cost)));
        var rows = lines
            .Skip(Offset)
            .Take(Limit)
            .Select(line => new DeskRow(
                $"{line.Branch}/{line.Sku}",
                line.Name + (line.Archived ? " (archived)" : ""),
                $"{line.Sku} · {line.Branch} · {Quantity.Format(line.Quantity)} {line.Unit} · {CostNote(line.Quantity, line.Cost)}",
                Money.Format(StockValue(line.Quantity, line.Cost)),
                "",
                []
            ))
            .ToList();
        return new(
            $"Total {Money.Format(total)} for {lines.Count} matching stock lines. Negative stock and items without a cost have zero value.",
            [],
            rows
        );
    }

    private static long StockValue(long quantity, long? cost) =>
        quantity > 0 && cost.HasValue ? Money.MulQuantity(cost.Value, quantity) : 0;

    private static string CostNote(long quantity, long? cost) =>
        quantity < 0 ? "Negative stock · check the quantity"
        : cost is null ? "No recorded cost"
        : $"Last cost {Money.Format(cost.Value)}";

    private async Task<Section> MovementsAsync(CancellationToken ct)
    {
        var rows = await Db.QueryAsync(
            $"""
            SELECT m.id,p.name,p.sku,p.base_unit,b.name,m.occurred_at,m.reason,m.quantity_thousandths,
                coalesce(d.payload->>'reference',s.receipt_number),m.unit_cost
            FROM stock_movement m JOIN branch b ON b.org_id=m.org_id AND b.id=m.branch_id
            JOIN product p ON p.org_id=m.org_id AND p.id=m.product_id
            LEFT JOIN stock_document d ON d.org_id=m.org_id AND d.id=m.document_id
            LEFT JOIN sale s ON s.org_id=m.org_id AND s.id=m.sale_id
            WHERE m.org_id={Org} AND (cardinality({Branches})=0 OR m.branch_id=ANY({Branches}))
              AND (p.name ILIKE {Pattern} OR p.sku ILIKE {Pattern} OR b.name ILIKE {Pattern}
                OR s.receipt_number ILIKE {Pattern} OR d.payload->>'reference' ILIKE {Pattern})
            ORDER BY m.occurred_at DESC,m.id DESC LIMIT {Limit} OFFSET {Offset}
            """,
            r => new DeskRow(
                r.GetGuid(0).ToString(),
                r.GetString(1),
                $"{r.GetString(2)} · {r.GetString(4)} · {r.Time(5):dd MMM yyyy HH:mm} · {r.GetString(6)} {r.Text(8)}"
                    + (r.Maybe<long>(9) is { } cost ? $" · Unit cost {Money.Format(cost)}" : ""),
                $"{Quantity.Format(r.GetInt64(7))} {r.GetString(3)}",
                "",
                []
            ),
            ct
        );
        return new("Find a product, branch, receipt number or reference. Newest movements come first.", [], rows);
    }
}
