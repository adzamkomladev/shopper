using System.Text.Json;
using Shopper.Application.Catalogue;
using Shopper.Application.Changes;
using Shopper.Contracts;
using Shopper.Domain;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Management;

internal sealed partial record Desk
{
    private async Task<Section> MappingsAsync(CancellationToken ct)
    {
        var rows = await Db.QueryAsync(
            $"""
            SELECT id,prefix,product_start,product_length,value_start,value_length,coalesce(unit,kind),decimals,xmin::text
            FROM barcode_mapping WHERE org_id={Org} AND prefix::text ILIKE {Pattern} AND ({Target}::text IS NULL OR id::text={Target})
            ORDER BY prefix
            """,
            r => new DeskRow(
                r.GetGuid(0).ToString(),
                $"Prefix {r.GetInt32(1)}",
                $"Product from {r.GetInt32(2)} for {r.GetInt32(3)} digits · Value from {r.GetInt32(4)} for {r.GetInt32(5)} digits",
                $"{r.GetString(6)} · {r.GetInt32(7)} decimals",
                r.GetString(8),
                May("product.write")
                    ?
                    [
                        new(
                            "edit",
                            "Edit label",
                            Fields(
                                r.GetInt32(1),
                                r.GetInt32(2),
                                r.GetInt32(3),
                                r.GetInt32(4),
                                r.GetInt32(5),
                                r.GetString(6),
                                r.GetInt32(7)
                            ),
                            true
                        ),
                    ]
                    : []
            ),
            ct
        );
        return new(
            "EAN-13 scale labels start with 20 to 29. Count positions from zero. Keep the final check digit free.",
            May("product.write") ? [new("add", "Add scale label", Fields(21, 2, 5, 7, 5, "kg", 3))] : [],
            rows
        );

        static DeskField[] Fields(int prefix, int start, int length, int value, int digits, string kind, int decimals) =>
            [
                new("prefix", "Prefix", prefix.ToString()),
                new("productStart", "Product starts at", start.ToString()),
                new("productLength", "Product digits", length.ToString()),
                new("valueStart", "Value starts at", value.ToString()),
                new("valueLength", "Value digits", digits.ToString()),
                Choice("kind", "Value represents", [new("kg", "Kilograms"), new("g", "Grams"), new("price", "Price")], kind),
                new("decimals", "Decimal places", decimals.ToString()),
            ];
    }

    private async Task SetMappingAsync(CommandScope scope, DeskEdit edit, CancellationToken ct)
    {
        int Number(string field, int min, int max) =>
            int.TryParse(edit.Values[field], out var n) && n >= min && n <= max
                ? n
                : throw new RuleException("MALFORMED", $"Check {field}. Enter a whole number between {min} and {max}.");
        var prefix = Number("prefix", 20, 29);
        var product = Number("productStart", 2, 11);
        var length = Number("productLength", 1, 10);
        var value = Number("valueStart", 2, 11);
        var digits = Number("valueLength", 1, 10);
        var decimals = Number("decimals", 0, 4);
        if (product + length > 12 || value + digits > 12 || product + length > value && value + digits > product)
            throw new RuleException("MALFORMED", "Keep product and value digits separate and before the last digit.");
        var id = edit.Id == "" ? edit.RequestId : Guid.Parse(edit.Id);
        var kind = edit.Values["kind"] == "price" ? "price" : "weight";
        var unit = kind == "weight" ? edit.Values["kind"] : null;
        if (edit.Id != "")
        {
            var old = (await CatalogueReader.LabelMappingsAsync(Db, Org, ct)).Single(m => m.Id == id);
            await ReferenceHistory.RememberAsync(
                scope,
                "mapping",
                old.Prefix.ToString(),
                JsonSerializer.Serialize(old, DomainJson.Default.LabelMapping),
                ct
            );
            if (old.Prefix != prefix)
                await ReferenceHistory.RememberAsync(scope, "mapping", prefix.ToString(), "", ct);
        }
        else
            await ReferenceHistory.RememberAsync(scope, "mapping", prefix.ToString(), "", ct);
        if (edit.Id == "")
            await Db.ExecuteAsync(
                $"""
                INSERT INTO barcode_mapping(org_id,id,prefix,product_start,product_length,value_start,value_length,kind,unit,decimals)
                VALUES({Org},{id},{prefix},{product},{length},{value},{digits},{kind},{unit},{decimals})
                """,
                ct
            );
        else
            await Db.ExecuteAsync(
                $"""
                UPDATE barcode_mapping SET prefix={prefix},product_start={product},product_length={length},
                  value_start={value},value_length={digits},kind={kind},unit={unit},decimals={decimals}
                WHERE org_id={Org} AND id={id}
                """,
                ct
            );
        var mapping = (await CatalogueReader.LabelMappingsAsync(Db, Org, ct)).Single(m => m.Id == id);
        await ChangeFeed.RecordAsync(
            scope,
            [new("barcode-mapping", id, "upsert", JsonSerializer.SerializeToNode(mapping, DomainJson.Default.LabelMapping)!)],
            await ChangeFeed.AffectedStoresAsync(scope, null, ct),
            ct
        );
    }
}
