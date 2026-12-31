using Shopper.Contracts;
using Shopper.Persistence;

namespace Shopper.Application.Management;

internal sealed partial record Desk
{
    private async Task<Section> RecordsAsync(CancellationToken ct)
    {
        var rows = await Db.QueryAsync(
            $"""
            SELECT d.id,b.name,d.kind,d.occurred_at,d.payload->>'reference',s.name,
                string_agg(p.sku||' '||trim_scale(COALESCE(line->>'countedThousandths',line->>'quantityThousandths')::numeric/1000)||' '||p.base_unit,', ' ORDER BY p.sku),
                string_agg(p.sku,', ' ORDER BY p.sku) FILTER(WHERE p.id=ANY(d.skipped_product_ids))
            FROM stock_document d JOIN branch b ON b.org_id=d.org_id AND b.id=d.branch_id
            LEFT JOIN supplier s ON s.org_id=d.org_id AND s.id=d.supplier_id
            LEFT JOIN LATERAL jsonb_array_elements(d.payload->'lines') line ON true
            LEFT JOIN product p ON p.org_id=d.org_id AND p.id::text=line->>'productId'
            WHERE d.org_id={Org} AND (cardinality({Branches})=0 OR d.branch_id=ANY({Branches}))
              AND d.occurred_at >= {Day}::date::timestamp AT TIME ZONE 'UTC' AND d.occurred_at < {Day.AddDays(
                1
            )}::date::timestamp AT TIME ZONE 'UTC'
            GROUP BY d.id,b.name,s.name
            HAVING {Search}='' OR d.payload->>'reference' ILIKE {Pattern}
                OR bool_or(p.sku ILIKE {Pattern} OR p.name ILIKE {Pattern})
            ORDER BY d.occurred_at DESC,d.id LIMIT {Limit} OFFSET {Offset}
            """,
            r => new DeskRow(
                r.GetGuid(0).ToString(),
                r.Text(4) ?? r.GetString(2),
                $"{r.GetString(1)} · {r.GetString(2)} · {r.Time(3):HH:mm} {r.Text(5)}\n{r.Text(6)}",
                r.Text(7) is { } skipped ? $"Check skipped items: {skipped}" : "",
                "",
                []
            ),
            ct
        );
        return new("Goods received, counts and adjustments for the selected day. Skipped items need a new count.", [], rows);
    }
}
