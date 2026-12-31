using System.Text.Json;
using Npgsql;
using Shopper.Domain;
using Shopper.Domain.Catalogue;
using Shopper.Domain.Sales;
using Shopper.Persistence;

namespace Shopper.Application.Orders;

internal sealed record OrderItem(Guid? ProductId, string Name, string Unit, TaxSnapshot Tax);

/// <summary>Goods kept, missing and replaced. A saved pick changes the sale only when the shop confirms it.</summary>
internal sealed record OrderGoods(OrderItem[] Kept, OrderItem[] Credits, OrderItem[] Substitutes)
{
    internal OrderItem[] Sold => [.. Kept, .. Substitutes];

    internal static async Task<OrderGoods> ReadAsync(
        NpgsqlConnection db,
        Guid org,
        Guid order,
        CancellationToken ct,
        bool includePicks = true
    )
    {
        var lines = await db.QueryAsync(
            $"""
            WITH credits AS MATERIALIZED (
              SELECT DISTINCT product_id,tax FROM order_report_line
              WHERE org_id={org} AND order_id={order} AND source='adjustment' AND kind='refund'
                AND EXISTS (SELECT FROM online_order_adjustment WHERE org_id={org} AND order_id={order})
            )
            SELECT l.product_id,l.payload->>'name',l.payload->>'baseUnit',l.payload->'tax',l.quantity_thousandths,
              p.picked_thousandths,p.substitute_product_id,p.substitute_payload->>'name',p.substitute_payload->>'baseUnit',
              p.substitute_payload->'tax',p.substitute_quantity_thousandths,p.substitute_gross,
              (SELECT c.tax FROM credits c WHERE c.product_id=l.product_id
                 AND (c.tax->>'quantityThousandths')::bigint=l.quantity_thousandths-p.picked_thousandths)
            FROM online_order_line l LEFT JOIN online_order_pick p
              ON p.org_id=l.org_id AND p.order_id=l.order_id AND p.line_id=l.id AND {includePicks}
            WHERE l.org_id={org} AND l.order_id={order} ORDER BY l.position
            """,
            r => new
            {
                Item = new OrderItem(
                    r.Maybe<Guid>(0),
                    r.GetString(1),
                    r.Text(2) ?? "each",
                    JsonSerializer.Deserialize(r.GetString(3), DomainJson.Default.TaxSnapshot)!
                ),
                Ordered = r.GetInt32(4),
                Picked = r.Maybe<int>(5) ?? r.GetInt32(4),
                Substitute = r.Maybe<Guid>(6) is { } product
                    ? new OrderItem(
                        product,
                        r.GetString(7),
                        r.Text(8) ?? "each",
                        JsonSerializer.Deserialize(r.GetString(9), DomainJson.Default.TaxSnapshot)!
                    )
                    : null,
                Quantity = r.Maybe<int>(10),
                Gross = r.Maybe<long>(11),
                Credit = r.Text(12) is { } tax ? JsonSerializer.Deserialize(tax, DomainJson.Default.TaxSnapshot) : null,
            },
            ct
        );
        List<OrderItem> kept = [],
            credits = [],
            substitutes = [];
        foreach (var line in lines)
        {
            var item = line.Item;
            if (item.Tax.QuantityThousandths != line.Ordered || line.Picked > line.Ordered)
                throw new RuleException("CONFLICT", "Review the picked quantity against the original order.");
            if (item.ProductId is null || line.Picked == line.Ordered)
            {
                kept.Add(item);
                continue;
            }
            // Earlier services rounded individual credits. Keep the tax they actually recorded.
            var credit = line.Credit ?? Missing(item.Tax, line.Ordered - line.Picked);
            credits.Add(item with { Tax = credit });
            if (line.Picked > 0)
                kept.Add(item with { Tax = Remainder(item.Tax, credit, line.Picked) });
            if (line.Substitute is not { } replacement)
                continue;
            if (
                replacement.Tax.QuantityThousandths != line.Quantity
                || replacement.Tax.Gross != line.Gross
                || replacement.Tax.Gross > credit.Gross
            )
                throw new RuleException("CONFLICT", "Check the substitute quantity and price before finishing.");
            substitutes.Add(replacement);
        }
        return new([.. kept], [.. credits], [.. substitutes]);
    }

    internal static TaxSnapshot Missing(TaxSnapshot original, long missing) =>
        missing == original.QuantityThousandths ? original : Tax.Line(Input(original) with { QuantityThousandths = missing });

    internal static TaxSnapshot Capped(TaxSnapshot quoted, long maximum)
    {
        if (quoted.Gross <= maximum)
            return quoted;
        if (quoted.PriceMode != PriceModes.Inclusive)
            throw new RuleException("PRICE", "Choose a cheaper substitute or a smaller quantity.");
        return Tax.FromGross(Input(quoted), maximum, 0);
    }

    private static TaxInput Input(TaxSnapshot tax) =>
        new(tax.Rule, tax.On, tax.TaxClass, tax.PriceMode, tax.Registered, tax.UnitPrice, tax.QuantityThousandths);

    // Requoting the retained quantity independently could lose a rounding unit of tax.
    private static TaxSnapshot Remainder(TaxSnapshot original, TaxSnapshot credit, long kept) =>
        original with
        {
            QuantityThousandths = kept,
            Base = Money.Subtract(original.Base, credit.Base),
            Vat = Money.Subtract(original.Vat, credit.Vat),
            Nhil = Money.Subtract(original.Nhil, credit.Nhil),
            Getfund = Money.Subtract(original.Getfund, credit.Getfund),
            Covid = Money.Subtract(original.Covid, credit.Covid),
            Gross = Money.Subtract(original.Gross, credit.Gross),
            RoundingAdjustment = Money.Subtract(original.RoundingAdjustment, credit.RoundingAdjustment),
        };
}
