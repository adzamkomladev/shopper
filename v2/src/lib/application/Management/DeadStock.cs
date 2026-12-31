using Shopper.Contracts;
using Shopper.Domain;
using Shopper.Persistence;

namespace Shopper.Application.Management;

internal sealed partial record Desk
{
    private async Task<Section> DeadStockAsync(int days, CancellationToken ct)
    {
        if (days is not (30 or 60 or 90))
            throw new RuleException("MALFORMED", "Choose 30, 60 or 90 days without sales.");
        var end = Day.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var lines = await Db.QueryAsync(
            $"""
            SELECT b.id,p.id,b.name,p.sku,p.name,p.base_unit,sum(m.quantity_thousandths)::bigint,
              max(m.occurred_at) FILTER(WHERE m.reason='sale'),
              (array_agg(m.unit_cost ORDER BY m.occurred_at DESC,m.id DESC)
                FILTER(WHERE m.reason='receipt' AND m.unit_cost IS NOT NULL))[1]
            FROM stock_movement m JOIN branch b ON b.org_id=m.org_id AND b.id=m.branch_id
            JOIN product p ON p.org_id=m.org_id AND p.id=m.product_id AND p.archived_at IS NULL
            WHERE m.org_id={Org} AND m.occurred_at<{end} AND (cardinality({Branches})=0 OR m.branch_id=ANY({Branches}))
              AND (p.name ILIKE {Pattern} OR p.sku ILIKE {Pattern} OR b.name ILIKE {Pattern})
            GROUP BY p.id,b.id HAVING sum(m.quantity_thousandths)>0
              AND NOT bool_or(m.reason='sale' AND m.occurred_at>={end.AddDays(-days)})
            ORDER BY p.name,p.id,b.id
            """,
            r =>
            {
                var quantity = r.GetInt64(6);
                var cost = r.Maybe<long>(8);
                var last = r.IsDBNull(7) ? "Never sold" : $"Last sale {r.Time(7):dd MMM yyyy}";
                return new
                {
                    Id = $"{r.GetGuid(0)}/{r.GetGuid(1)}",
                    Name = r.GetString(4),
                    Detail = $"{r.GetString(3)} · {r.GetString(2)} · {Quantity.Format(quantity)} {r.GetString(5)}"
                        + $"\n{last} · {CostNote(quantity, cost)}",
                    Value = StockValue(quantity, cost),
                };
            },
            ct
        );
        var total = Money.Sum(lines.Select(line => line.Value));
        var rows = lines
            .OrderByDescending(line => line.Value)
            .Skip(Offset)
            .Take(Limit)
            .Select(line => new DeskRow(line.Id, line.Name, line.Detail, Money.Format(line.Value), "", []))
            .ToList();
        return new(
            $"{Money.Format(total)} in stock with no sales for {days} days through {Day:dd MMM yyyy}. Includes items never sold.",
            [],
            rows
        );
    }
}
