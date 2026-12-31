using Shopper.Contracts;
using Shopper.Domain;
using Shopper.Persistence;

namespace Shopper.Application.Management;

internal sealed partial record Desk
{
    private async Task<Section> SuppliersAsync(CancellationToken ct)
    {
        var rows = await Db.QueryAsync(
            $"""
            SELECT id,name,phone,email,xmin::text FROM supplier WHERE org_id={Org}
            AND ({Target}::text IS NULL OR id::text={Target}) AND name ILIKE {Pattern}
            ORDER BY name,id LIMIT {Limit} OFFSET {Offset}
            """,
            r => new DeskRow(
                r.GetGuid(0).ToString(),
                r.GetString(1),
                r.Text(2) ?? "",
                r.Text(3) ?? "",
                r.GetString(4),
                May("product.write") ? [new("edit", "Edit supplier", Fields(r.GetString(1), r.Text(2), r.Text(3)))] : []
            ),
            ct
        );
        return new(
            "Keep the supplier details used on goods receipts.",
            May("product.write") ? [new("add", "Add supplier", Fields("", null, null))] : [],
            rows
        );

        static DeskField[] Fields(string name, string? phone, string? email) =>
            [
                new("name", "Supplier name", name),
                new("phone", "Phone", phone ?? "", Required: false),
                new("email", "Email", email ?? "", "email", Required: false),
            ];
    }

    private Task SupplierAsync(DeskEdit edit, CancellationToken ct)
    {
        var v = edit.Values;
        if (edit.Action == "add")
            return Db.ExecuteAsync(
                $"""
                INSERT INTO supplier(id,org_id,name,phone,email)
                VALUES({edit.RequestId},{Org},{v["name"]},nullif({v["phone"]},''),nullif({v["email"]},''))
                """,
                ct
            );
        return Db.ExecuteAsync(
            $"""
            UPDATE supplier SET name={v["name"]},phone=nullif({v["phone"]},''),email=nullif({v["email"]},''),updated_at=now()
            WHERE org_id={Org} AND id={Guid.Parse(edit.Id)}
            """,
            ct
        );
    }
}
