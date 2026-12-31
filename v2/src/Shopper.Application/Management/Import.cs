using System.Text.Json.Nodes;
using Shopper.Application.Catalogue;
using Shopper.Contracts;
using Shopper.Domain.Audit;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Management;

internal sealed partial record Desk
{
    internal sealed record Batch(List<Change> Changes, DeskResult Report, JsonObject Summary);

    internal sealed record Change(Spreadsheet Row, Guid? Product, bool Update, bool Reprice);

    // Check and commit read the same catalogue under the shop lock. A change to a reviewed row invalidates the batch.
    internal async Task<Batch> CheckBatchAsync(string rows, CancellationToken ct)
    {
        var input = Spreadsheet.Read(rows);
        var skus = input.Select(row => row.Sku).ToArray();
        var taxes = await Db.QueryAsync($"SELECT code FROM tax_class WHERE org_id={Org}", r => r.GetString(0), ct);
        var codes = input.SelectMany(row => row.Codes.Keys).ToArray();
        var owners = (
            await Db.QueryAsync(
                $"SELECT code,product_id,quantity_thousandths FROM product_barcode WHERE org_id={Org} AND code=ANY({codes}) ORDER BY code",
                r => (Code: r.GetString(0), Product: r.GetGuid(1), Quantity: r.GetInt32(2)),
                ct
            )
        ).ToDictionary(b => b.Code);
        var products = await Db.QueryAsync(
            $"""
            SELECT p.sku,p.id,p.name,p.archived_at IS NOT NULL,t.code,q.amount,
                   concat(p.id,'/',p.xmin::text,'/',q.id,'/',q.amount),p.base_unit,p.online_visible,s.name,c.name,parent.name
            FROM product p JOIN tax_class t ON t.org_id=p.org_id AND t.id=p.tax_class_id
            LEFT JOIN supplier s ON s.org_id=p.org_id AND s.id=p.supplier_id
            LEFT JOIN category c ON c.org_id=p.org_id AND c.id=p.category_id
            LEFT JOIN category parent ON parent.org_id=c.org_id AND parent.id=c.parent_id
            LEFT JOIN LATERAL (SELECT id,amount FROM price WHERE org_id=p.org_id AND product_id=p.id
                AND branch_id IS NULL AND valid_from<=now() AND (valid_to IS NULL OR valid_to>now())
                ORDER BY valid_from DESC,id DESC LIMIT 1) q ON true
            WHERE p.org_id={Org} AND p.sku=ANY({skus}) ORDER BY p.id
            """,
            r => new
            {
                Sku = r.GetString(0),
                Id = r.GetGuid(1),
                Name = r.GetString(2),
                Archived = r.GetBoolean(3),
                Tax = r.GetString(4),
                Price = r.Maybe<long>(5),
                Version = r.GetString(6),
                Unit = r.GetString(7),
                Online = r.GetBoolean(8),
                Supplier = r.Text(9),
                Category = r.Text(10),
                Parent = r.Text(11),
            },
            ct
        );
        var bySku = products.ToDictionary(p => p.Sku);
        var changes = new List<Change>();
        foreach (var row in input)
        {
            var item = bySku.GetValueOrDefault(row.Sku);
            foreach (var pair in row.Codes)
                if (owners.TryGetValue(pair.Key, out var owner) && (owner.Product != item?.Id || owner.Quantity != pair.Value))
                    throw Spreadsheet.Invalid(row.Line, "The barcode already identifies another product or pack size.");
            if (item is null)
            {
                if (!taxes.Contains(row.Tax))
                    throw Spreadsheet.Invalid(row.Line, "Give the new product a valid tax class.");
                changes.Add(new(row, null, false, false));
                continue;
            }
            if (item.Archived)
                throw Spreadsheet.Invalid(row.Line, "This SKU belongs to an archived product.");
            if (row.Tax != "" && row.Tax != item.Tax)
                throw Spreadsheet.Invalid(row.Line, "Use the product’s current tax class or leave it blank.");
            if (row.Unit != "" && row.Unit != item.Unit)
                throw Spreadsheet.Invalid(row.Line, "Keep the current unit so existing stock retains its meaning.");
            var category = row.Category != "" ? row.Category : row.Department;
            var parent = row.Category != "" && row.Department != "" ? row.Department : null;
            var update =
                item.Name != row.Name
                || row.Online is { } online && online != item.Online
                || row.Supplier != "" && !string.Equals(item.Supplier, row.Supplier, StringComparison.OrdinalIgnoreCase)
                || category != ""
                    && (
                        !string.Equals(item.Category, category, StringComparison.OrdinalIgnoreCase)
                        || !string.Equals(item.Parent, parent, StringComparison.OrdinalIgnoreCase)
                    )
                || row.Codes.Keys.Any(code => !owners.ContainsKey(code));
            if (update || item.Price != row.Amount)
                changes.Add(new(row, item.Id, update, item.Price != row.Amount));
        }
        var added = changes.Count(change => change.Product is null);
        var updated = changes.Count - added;
        var unchanged = input.Count - changes.Count;
        var hash = CanonicalJson.Sha256(rows);
        var current = string.Join(',', products.Select(p => p.Version));
        var existing = string.Join(',', owners.Select(b => $"{b.Key}/{b.Value.Product}/{b.Value.Quantity}"));
        // Suppliers and categories can be renamed without touching the product row.
        var suppliers = input.Select(r => r.Supplier).Where(n => n != "").ToArray();
        var categories = input.SelectMany(r => new[] { r.Department, r.Category }).Where(n => n != "").ToArray();
        var references = await Db.QueryAsync(
            $"""
            SELECT id,xmin::text FROM supplier WHERE org_id={Org}
              AND lower(name) IN (SELECT lower(unnest({suppliers}::text[])))
            UNION ALL SELECT id,xmin::text FROM category WHERE org_id={Org}
              AND lower(name) IN (SELECT lower(unnest({categories}::text[])))
            ORDER BY id
            """,
            r => $"{r.GetGuid(0)}/{r.GetString(1)}",
            ct
        );
        var preview = CanonicalJson.Sha256($"{Org}/{hash}/{current}/{existing}/{string.Join(',', references)}");
        return new(
            changes,
            new($"{added} to create, {updated} to update, {unchanged} unchanged.", Preview: preview),
            new JsonObject
            {
                ["sha256"] = hash,
                ["created"] = added,
                ["updated"] = updated,
                ["unchanged"] = unchanged,
            }
        );
    }

    internal async Task ImportAsync(CommandScope scope, Batch batch, CancellationToken ct)
    {
        foreach (var change in batch.Changes)
        {
            var row = change.Row;
            if (change.Product is not { } id)
            {
                var add = new DeskEdit(
                    "catalogue",
                    "add",
                    Guid.CreateVersion7(),
                    "",
                    "",
                    new()
                    {
                        ["sku"] = row.Sku,
                        ["name"] = row.Name,
                        ["price"] = row.Price,
                        ["tax"] = row.Tax,
                        ["unit"] = row.Unit == "" ? "each" : row.Unit,
                        ["barcode"] = "",
                    }
                );
                await ProductAsync(scope, add, ct, row);
                continue;
            }
            if (change.Update)
            {
                await DetailsAsync(scope, id, row, ct);
                await PublishProductAsync(scope, id, null, ct);
            }
            if (change.Reprice)
            {
                var outcome = await Prices.ApplyAsync(scope, id, new(row.Amount, "Spreadsheet import"), ct);
                await scope.AuditAsync("price.set", outcome.Audit!, ct);
            }
        }
    }
}
