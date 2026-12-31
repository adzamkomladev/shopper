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

    internal sealed record Change(Spreadsheet Row, Guid? Product, bool Rename, bool Reprice);

    // Check and commit read the same catalogue under the shop lock. A change to a reviewed row invalidates the batch.
    internal async Task<Batch> CheckBatchAsync(string rows, CancellationToken ct)
    {
        var input = Spreadsheet.Read(rows);
        var skus = input.Select(row => row.Sku).ToArray();
        var taxes = await Db.QueryAsync($"SELECT code FROM tax_class WHERE org_id={Org}", r => r.GetString(0), ct);
        var products = await Db.QueryAsync(
            $"""
            SELECT p.sku,p.id,p.name,p.archived_at IS NOT NULL,t.code,q.amount,
                   concat(p.id,'/',p.xmin::text,'/',q.id,'/',q.amount)
            FROM product p JOIN tax_class t ON t.org_id=p.org_id AND t.id=p.tax_class_id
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
            },
            ct
        );
        var bySku = products.ToDictionary(p => p.Sku);
        var changes = new List<Change>();
        foreach (var row in input)
        {
            if (!bySku.TryGetValue(row.Sku, out var item))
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
            if (item.Name != row.Name || item.Price != row.Amount)
                changes.Add(new(row, item.Id, item.Name != row.Name, item.Price != row.Amount));
        }
        var added = changes.Count(change => change.Product is null);
        var updated = changes.Count - added;
        var unchanged = input.Count - changes.Count;
        var hash = CanonicalJson.Sha256(rows);
        var preview = CanonicalJson.Sha256($"{Org}/{hash}/{string.Join(',', products.Select(p => p.Version))}");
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
                        ["unit"] = "each",
                        ["barcode"] = "",
                    }
                );
                await ProductAsync(scope, add, ct);
                continue;
            }
            if (change.Rename)
            {
                await Db.ExecuteAsync($"UPDATE product SET name={row.Name},updated_at=now() WHERE org_id={Org} AND id={id}", ct);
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
