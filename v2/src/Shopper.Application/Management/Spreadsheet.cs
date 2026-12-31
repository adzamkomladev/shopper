using Microsoft.VisualBasic.FileIO;
using Shopper.Contracts;
using Shopper.Domain;

namespace Shopper.Application.Management;

internal sealed record Spreadsheet(
    int Line,
    string Sku,
    string Name,
    string Price,
    long Amount,
    string Tax,
    string Unit,
    string Department,
    string Category,
    string Supplier,
    bool? Online,
    Dictionary<string, int> Codes
)
{
    internal static List<Spreadsheet> Read(string rows)
    {
        var sheet = rows.StartsWith(Workbook.Prefix, StringComparison.Ordinal) ? Workbook.Read(rows) : Delimited(rows);
        var first = sheet
            .Take(10)
            .Select(row => row.Select(Heading).ToArray())
            .FirstOrDefault(row => row.Contains("sku") && row.Contains("name") && row.Contains("price"));
        if (first is null || first.Where(h => h != "").Distinct().Count() != first.Count(h => h != ""))
            throw new RuleException(
                "MALFORMED",
                "Use headings SKU, Name, Selling Price and Tax Class. Check for duplicate columns."
            );
        var start = sheet.FindIndex(row => row.Select(Heading).SequenceEqual(first)) + 1;
        var result = new List<Spreadsheet>();
        var seen = new HashSet<string>();
        var assigned = new HashSet<string>();
        foreach (var fields in sheet.Skip(start))
        {
            var line = start + result.Count + 1;
            if (result.Count == 100)
                throw new RuleException("MALFORMED", "Import up to 100 products at a time.");
            if (fields.Skip(first.Length).Any(s => s.Length > 0) || fields.Any(s => s.Length > 200 || s.Any(char.IsControl)))
                throw Invalid(line, "Check the number of columns and the length of each entry.");
            string Cell(string key) => fields.ElementAtOrDefault(Array.IndexOf(first, key)) ?? "";
            var sku = Cell("sku");
            if (sku.Length is 0 or > 80 || Cell("name") == "")
                throw Invalid(line, "Give each product a SKU and name.");
            if (!seen.Add(sku))
                throw Invalid(line, "This SKU occurs more than once.");
            var price = Cell("price");
            foreach (var currency in new[] { "GHS", "GH₵", "₵" })
            {
                if (price.StartsWith(currency, StringComparison.OrdinalIgnoreCase))
                    price = price[currency.Length..].TrimStart();
                else if (price.EndsWith(currency, StringComparison.OrdinalIgnoreCase))
                    price = price[..^currency.Length].TrimEnd();
                else
                    continue;
                break;
            }
            if (price.Contains(','))
            {
                var parts = price.Split('.')[0].Split(',');
                if (
                    parts[0].Length is < 1 or > 3
                    || parts.Skip(1).Any(s => s.Length != 3)
                    || price.Split('.').Skip(1).Any(s => s.Contains(','))
                )
                    throw Invalid(line, "Check the thousands separators in the selling price.");
                price = price.Replace(",", "");
            }
            if (!Money.TryParse(price, out var amount) || PriceRules.Refuse(new(amount, "Spreadsheet import")) is not null)
                throw Invalid(line, "Check the selling price. Use an amount like 12.50.");
            var tax = Cell("tax").ToLowerInvariant() switch
            {
                "zero" or "zero rated" or "0%" => "zero-rated",
                "vat" or "15%" => "standard",
                "none" => "exempt",
                var value => value,
            };
            var unit = Cell("unit").ToLowerInvariant();
            if (unit is not ("" or "each" or "kg" or "g" or "l" or "ml"))
                throw Invalid(line, "Use each, kg, g, l or ml as the unit.");
            bool? online = Cell("online").ToLowerInvariant() switch
            {
                "" => null,
                "yes" or "true" or "1" => true,
                "no" or "false" or "0" => false,
                _ => throw Invalid(line, "Use Yes or No for Online."),
            };
            var codes = new Dictionary<string, int>();
            foreach (var code in Cell("barcodes").Split([';', ',', '|', ' '], StringSplitOptions.RemoveEmptyEntries))
                codes[code] = 1000;
            if (Cell("pack barcode") != "" || Cell("pack qty") != "")
            {
                var qty = Cell("pack qty");
                if (
                    qty.Length is 0 or > 6
                    || !qty.All(char.IsAsciiDigit)
                    || qty[0] == '0'
                    || !codes.TryAdd(Cell("pack barcode"), int.Parse(qty) * 1000)
                )
                    throw Invalid(line, "Give a distinct pack barcode and a whole pack quantity above zero.");
            }
            foreach (var code in codes.Keys)
            {
                if (
                    code.Length is not (8 or 12 or 13)
                    || !code.All(char.IsAsciiDigit)
                    || code.Reverse().Select((c, i) => (c - '0') * (i % 2 == 0 ? 1 : 3)).Sum() % 10 != 0
                )
                    throw Invalid(line, "Check the EAN or UPC barcode and its check digit.");
                if (!assigned.Add(code))
                    throw Invalid(line, "This barcode belongs to more than one product in the file.");
            }
            result.Add(
                new(
                    line,
                    sku,
                    Cell("name"),
                    price,
                    amount,
                    tax,
                    unit,
                    Cell("department"),
                    Cell("category"),
                    Cell("supplier"),
                    online,
                    codes
                )
            );
        }
        return result.Count > 0 ? result : throw new RuleException("MALFORMED", "Add products below the headings.");
    }

    private static string Heading(string input) =>
        input.Trim().ToLowerInvariant() switch
        {
            "code" => "sku",
            "description" => "name",
            "selling price" => "price",
            "barcode" => "barcodes",
            "tax class" or "vat" => "tax",
            var key => key,
        };

    private static List<string[]> Delimited(string rows)
    {
        using var parser = new TextFieldParser(new StringReader(rows.TrimStart('\uFEFF')));
        parser.SetDelimiters(rows.Split('\n', 2)[0].Contains('\t') ? "\t" : ",");
        var result = new List<string[]>();
        try
        {
            while (parser.ReadFields() is { } fields)
            {
                if (fields.Length > 50 || result.Count >= 110)
                    throw new RuleException("MALFORMED", "Use up to 50 columns and 100 products.");
                result.Add(fields);
            }
        }
        catch (MalformedLineException error)
        {
            throw Invalid(error.LineNumber, "Check the quotation marks and columns.");
        }
        return result;
    }

    public static RuleException Invalid(long line, string why) => new("MALFORMED", $"Row {line}. {why}");
}
