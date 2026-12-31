using System.Text.Json;
using System.Text.Json.Nodes;
using Shopper.Application.Orders;
using Shopper.Contracts;
using Shopper.Domain;
using Shopper.Domain.Sales;
using Shopper.Persistence;

namespace Shopper.Application.Management;

internal sealed partial record Desk
{
    private static DeskAction PickAction(Guid[] items, string[] labels) =>
        new(
            "record",
            "Record or correct a pick",
            [
                Choice("line", "Ordered item", [.. items.Select((id, i) => new DeskOption(id.ToString(), labels[i]))]),
                new("picked", "Original quantity picked (0 if none)"),
                new("sku", "Replacement SKU (optional)", Required: false),
                new("quantity", "Replacement quantity (if replacing)", Required: false),
            ]
        );

    private async Task RecordPickAsync(Guid order, Dictionary<string, string> values, CancellationToken ct)
    {
        var line = Guid.Parse(values["line"]);
        var original = await Db.FirstAsync(
            $"""
            SELECT o.branch_id,l.quantity_thousandths,l.payload->>'baseUnit',l.payload->>'tax'
            FROM online_order o JOIN online_order_line l ON l.org_id=o.org_id AND l.order_id=o.id
            WHERE o.org_id={Org} AND o.id={order} AND o.status='picking' AND l.id={line} AND l.product_id IS NOT NULL
            """,
            r => new
            {
                Branch = r.GetGuid(0),
                Ordered = r.GetInt32(1),
                Unit = r.Text(2) ?? "each",
                Tax = r.Text(3),
            },
            ct
        ) ?? throw Conflict();
        if (
            !Quantity.TryParse(values["picked"], out var picked)
            || picked > original.Ordered
            || original.Unit == "each" && picked % Quantity.One != 0
        )
            throw new RuleException(
                "MALFORMED",
                "Enter the actual quantity picked, up to the amount ordered. Count single items whole."
            );
        var missing = original.Ordered - picked;
        var sku = values["sku"];
        var quantity = values["quantity"];
        if ((sku == "") != (quantity == "") || missing == 0 && sku != "")
            throw new RuleException(
                "MALFORMED",
                "Only replace missing items. Enter both the replacement SKU and quantity or leave both blank."
            );
        var replacement = sku == "" ? null : await SubstituteAsync(original.Branch, sku, quantity, original.Tax, missing, ct);
        JsonObject? payload = replacement is null
            ? null
            : new()
            {
                ["name"] = replacement.Name,
                ["sku"] = replacement.Sku,
                ["baseUnit"] = replacement.BaseUnit,
                ["tax"] = JsonSerializer.SerializeToNode(replacement.Tax, DomainJson.Default.TaxSnapshot),
            };
        var outcome =
            replacement is not null ? "substituted"
            : missing == 0 ? "picked"
            : "short";
        await Db.ExecuteAsync(
            $"""
            INSERT INTO online_order_pick(org_id,order_id,line_id,outcome,picked_thousandths,picker_id,
              substitute_product_id,substitute_quantity_thousandths,substitute_gross,substitute_payload)
            VALUES({Org},{order},{line},{outcome},{(int)picked},{Actor},{replacement?.ProductId},
              {(int?)replacement?.Tax.QuantityThousandths},{replacement?.Tax.Gross},{payload})
            ON CONFLICT(org_id,order_id,line_id) DO UPDATE SET
              outcome=excluded.outcome,picked_thousandths=excluded.picked_thousandths,picker_id=excluded.picker_id,
              substitute_product_id=excluded.substitute_product_id,substitute_quantity_thousandths=excluded.substitute_quantity_thousandths,
              substitute_gross=excluded.substitute_gross,substitute_payload=excluded.substitute_payload,picked_at=now(),updated_at=now()
            """,
            ct
        );
        // The confirmation is based on every line in this order. A correction invalidates all prior reviews.
        await Db.ExecuteAsync($"UPDATE online_order SET updated_at=now() WHERE org_id={Org} AND id={order}", ct);
    }

    private async Task<SaleLine> SubstituteAsync(
        Guid branch,
        string sku,
        string quantity,
        string? tax,
        long missing,
        CancellationToken ct
    )
    {
        if (!Quantity.TryParse(quantity, out var requested) || requested == 0)
            throw new RuleException("MALFORMED", "Enter a positive quantity for the replacement.");
        var id = await Db.FirstAsync(
            $"SELECT id FROM product WHERE org_id={Org} AND sku={sku} AND archived_at IS NULL",
            r => r.GetGuid(0),
            ct
        );
        if (id == Guid.Empty)
            throw new RuleException("MALFORMED", "Check the replacement SKU.");
        var quote = await StorefrontQuote.ReadAsync(Db, Org, branch, [new(id, requested)], DateTimeOffset.UtcNow, ct);
        if (!quote.Ready)
            throw new RuleException("CONFLICT", quote.Lines[0].Problem ?? "Choose an available replacement.");
        var original = tax is null ? throw Conflict() : JsonSerializer.Deserialize(tax, DomainJson.Default.TaxSnapshot)!;
        var sold = quote.Sold.Single();
        return sold with { Tax = OrderGoods.Capped(sold.Tax, OrderGoods.Missing(original, missing).Gross) };
    }
}
