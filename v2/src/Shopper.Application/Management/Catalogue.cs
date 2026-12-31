using System.Text.Json;
using Shopper.Application.Catalogue;
using Shopper.Application.Changes;
using Shopper.Contracts;
using Shopper.Domain;
using Shopper.Domain.Catalogue;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Management;

internal sealed partial record Desk
{
    private async Task<Section> CatalogueAsync(CancellationToken ct)
    {
        var add = Wide("product.write");
        var taxes = await Db.QueryAsync(
            $"SELECT code,name FROM tax_class WHERE org_id={Org} ORDER BY code='standard' DESC,code",
            r => new DeskOption(r.GetString(0), r.GetString(1)),
            ct
        );
        var rows = await Db.QueryAsync(
            $"""
            SELECT p.id,p.name,p.sku,p.base_unit,t.name,
                concat(p.xmin::text,'/',(SELECT count(*) FROM price WHERE org_id=p.org_id AND product_id=p.id
                    AND branch_id IS NULL),'/',q.id),q.amount,
                (SELECT code FROM product_barcode WHERE org_id=p.org_id AND product_id=p.id AND quantity_thousandths=1000 ORDER BY code LIMIT 1)
            FROM product p JOIN tax_class t ON t.org_id=p.org_id AND t.id=p.tax_class_id
            LEFT JOIN LATERAL (SELECT id,amount FROM price WHERE org_id=p.org_id AND product_id=p.id
                AND branch_id IS NULL AND valid_from<=now() AND (valid_to IS NULL OR valid_to>now())
                ORDER BY valid_from DESC,id DESC LIMIT 1) q ON true
            WHERE p.org_id={Org} AND p.archived_at IS NULL AND ({Target}::text IS NULL OR p.id::text={Target})
                AND (p.name ILIKE {Pattern} OR p.sku ILIKE {Pattern} OR EXISTS
                (SELECT FROM product_barcode WHERE org_id=p.org_id AND product_id=p.id AND code={Search}))
            ORDER BY p.updated_at DESC,p.id DESC LIMIT {Limit} OFFSET {Offset}
            """,
            r => new DeskRow(
                r.GetGuid(0).ToString(),
                r.GetString(1),
                $"{r.GetString(2)} · {r.GetString(3)} · {r.GetString(4)} {r.Text(7)}",
                r.Maybe<long>(6) is { } amount ? Money.Format(amount) : "No price",
                r.GetString(5),
                add
                    ?
                    [
                        new(
                            "edit",
                            "Edit product",
                            [
                                new("name", "Product name", r.GetString(1)),
                                new("barcode", "Barcode", r.Text(7) ?? "", Required: false),
                            ]
                        ),
                        new(
                            "price",
                            "Change price",
                            [
                                new("amount", "Shop price", Kind: "money"),
                                new("reason", "Reason"),
                                new("start", "Start date (leave blank for now)", Kind: "date", Required: false),
                            ],
                            true
                        ),
                    ]
                    : []
            ),
            ct
        );
        DeskAction[] actions =
            add && taxes.Count > 0
                ?
                [
                    new(
                        "add",
                        "Add product",
                        [
                            new("sku", "SKU"),
                            new("name", "Product name"),
                            new("price", "Selling price", Kind: "money"),
                            Choice("tax", "Tax class", [.. taxes]),
                            new("barcode", "Barcode", Required: false),
                            Choice(
                                "unit",
                                "Unit",
                                [
                                    new("each", "Each"),
                                    new("kg", "Kilogram"),
                                    new("g", "Gram"),
                                    new("l", "Litre"),
                                    new("ml", "Millilitre"),
                                ]
                            ),
                        ]
                    ),
                    new("import", "Import products", [new("rows", "Spreadsheet rows", Kind: "spreadsheet")]),
                ]
                : [];
        return new("Find a product by name, SKU or barcode. Shop prices apply wherever there is no branch price.", actions, rows);
    }

    private async Task ProductAsync(CommandScope scope, DeskEdit edit, CancellationToken ct, Spreadsheet? details = null)
    {
        var add = edit.Action == "add";
        var id = add ? edit.RequestId : Guid.Parse(edit.Id);
        var form = edit.Values;
        if (edit.Action == "price")
        {
            DateTimeOffset? start =
                form["start"] == "" ? null : new DateTimeOffset(Date(form["start"]).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
            if (start <= DateTimeOffset.UtcNow)
                throw new RuleException("MALFORMED", "Choose a future date or leave the start blank to change the price now.");
            // A scheduled price can become active even after the form version was checked.
            var change = new SetPriceRequest(
                Amount(form["amount"]),
                form["reason"],
                ValidFrom: start,
                ExpectedVersion: edit.Version[(edit.Version.LastIndexOf('/') + 1)..]
            );
            var outcome = await Prices.ApplyAsync(scope, id, change, ct);
            await scope.AuditAsync("price.set", outcome.Audit!, ct);
            return;
        }
        var name = form["name"];
        var barcode = form["barcode"];
        if (name.Length > 200 || barcode.Length > 64 || form.GetValueOrDefault("sku")?.Length > 80)
            throw new RuleException("MALFORMED", "Check the length of the name, SKU and barcode.");
        Price? price = null;
        if (add)
        {
            var amount = Amount(form["price"]);
            if (PriceRules.Refuse(new(amount, "Opening price")) is { } error)
                throw new RuleException("PRICE_INVALID", error);
            await Db.ExecuteAsync(
                $"""
                INSERT INTO product(id,org_id,name,sku,base_unit,tax_class_id)
                SELECT {id},{Org},{name},{form["sku"]},{form["unit"]},id FROM tax_class WHERE org_id={Org} AND code={form["tax"]}
                """,
                ct
            );
            price = new Price(Guid.CreateVersion7(), Org, id, null, amount, IsoTime.Truncate(DateTimeOffset.UtcNow), null);
            await Db.ExecuteAsync(
                $"""
                INSERT INTO price(id,org_id,product_id,amount,valid_from,reason)
                VALUES({price.Id},{Org},{id},{amount},{price.ValidFrom},'Opening price')
                """,
                ct
            );
        }
        else
        {
            await Db.ExecuteAsync($"UPDATE product SET name={name},updated_at=now() WHERE org_id={Org} AND id={id}", ct);
            var retired = await Db.FirstAsync(
                $"""
                DELETE FROM product_barcode WHERE org_id={Org} AND code<>{barcode} AND id=(SELECT id FROM product_barcode
                WHERE org_id={Org} AND product_id={id} AND quantity_thousandths=1000 ORDER BY code LIMIT 1)
                RETURNING code
                """,
                r => r.GetString(0),
                ct
            );
            if (retired != null)
                await ReferenceHistory.RememberAsync(scope, "barcode", retired, id.ToString(), ct);
        }
        if (barcode.Length > 0)
        {
            var inserted = await Db.ExecuteAsync(
                $"""
                INSERT INTO product_barcode(org_id,product_id,code) SELECT {Org},{id},{barcode}
                WHERE NOT EXISTS (SELECT FROM product_barcode WHERE org_id={Org} AND product_id={id} AND code={barcode}
                    AND quantity_thousandths=1000)
                """,
                ct
            );
            if (inserted > 0)
                await ReferenceHistory.RememberAsync(scope, "barcode", barcode, "", ct);
        }
        if (details != null)
            await DetailsAsync(scope, id, details, ct);
        await PublishProductAsync(scope, id, price, ct);
    }

    private async Task PublishProductAsync(CommandScope scope, Guid id, Price? price, CancellationToken ct)
    {
        var product = (await CatalogueReader.ProductsAsync(Db, Org, [id], ct)).Single();
        var rows = new List<FeedRow>
        {
            new("product", id, "upsert", JsonSerializer.SerializeToNode(product, DomainJson.Default.Product)!),
        };
        if (price != null)
            rows.Add(FeedRow.Of(price));
        await ChangeFeed.RecordAsync(scope, rows, await ChangeFeed.AffectedStoresAsync(scope, null, ct), ct);
    }
}
