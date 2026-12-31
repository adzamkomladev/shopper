using Shopper.Application.Catalogue;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Management;

internal sealed partial record Desk
{
    // Blank optional columns preserve existing data. The preview has checked all barcode owners.
    private async Task DetailsAsync(CommandScope scope, Guid product, Spreadsheet row, CancellationToken ct)
    {
        Guid? category = null;
        if (row.Department != "")
            category = await CategoryAsync(row.Department, null, ct);
        if (row.Category != "")
            category = await CategoryAsync(row.Category, category, ct);
        Guid? supplier = null;
        if (row.Supplier != "")
        {
            supplier = await Db.FirstAsync(
                $"SELECT id FROM supplier WHERE org_id={Org} AND lower(name)=lower({row.Supplier})",
                r => (Guid?)r.GetGuid(0),
                ct
            );
            if (supplier == null)
                supplier = await Db.FirstAsync(
                    $"INSERT INTO supplier(org_id,name) VALUES({Org},{row.Supplier}) RETURNING id",
                    r => r.GetGuid(0),
                    ct
                );
        }
        await Db.ExecuteAsync(
            $"""
            UPDATE product SET name={row.Name},updated_at=now(),online_visible=coalesce({row.Online}::boolean,online_visible),
              category_id=coalesce({category}::uuid,category_id),supplier_id=coalesce({supplier}::uuid,supplier_id)
            WHERE org_id={Org} AND id={product}
            """,
            ct
        );
        foreach (var code in row.Codes)
        {
            var added = await Db.ExecuteAsync(
                $"""
                INSERT INTO product_barcode(org_id,product_id,code,quantity_thousandths)
                SELECT {Org},{product},{code.Key},{code.Value}
                WHERE NOT EXISTS(SELECT FROM product_barcode WHERE org_id={Org} AND code={code.Key})
                """,
                ct
            );
            if (added > 0)
                await ReferenceHistory.RememberAsync(scope, "barcode", code.Key, "", ct);
        }
    }

    private async Task<Guid> CategoryAsync(string name, Guid? parent, CancellationToken ct) =>
        await Db.FirstAsync(
            $"""
            SELECT id FROM category WHERE org_id={Org} AND lower(name)=lower({name})
              AND parent_id IS NOT DISTINCT FROM {parent}::uuid
            """,
            r => (Guid?)r.GetGuid(0),
            ct
        )
        ?? await Db.FirstAsync(
            $"INSERT INTO category(org_id,name,parent_id) VALUES({Org},{name},{parent}) RETURNING id",
            r => r.GetGuid(0),
            ct
        );
}
