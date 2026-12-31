using Microsoft.VisualBasic.FileIO;
using Shopper.Contracts;
using Shopper.Domain;

namespace Shopper.Application.Management;

internal sealed record Spreadsheet(int Line, string Sku, string Name, string Price, long Amount, string Tax)
{
    internal static List<Spreadsheet> Read(string rows)
    {
        using var parser = new TextFieldParser(new StringReader(rows.TrimStart('\uFEFF')));
        parser.SetDelimiters(rows.Split('\n', 2)[0].Contains('\t') ? "\t" : ",");
        var result = new List<Spreadsheet>();
        var seen = new HashSet<string>();
        try
        {
            if (
                parser.ReadFields() is not { } header
                || !header.SequenceEqual(["SKU", "Name", "Selling Price", "Tax Class"], StringComparer.OrdinalIgnoreCase)
            )
                throw new RuleException("MALFORMED", "Use the headings SKU, Name, Selling Price, Tax Class in that order.");
            while (parser.ReadFields() is { } fields)
            {
                var line = result.Count + 2;
                if (result.Count == 100)
                    throw new RuleException("MALFORMED", "Import up to 100 products at a time.");
                if (
                    fields.Length != 4
                    || fields[0].Length is 0 or > 80
                    || fields[1].Length is 0 or > 200
                    || fields.Any(f => f.Any(char.IsControl))
                )
                    throw Invalid(line, "Use four columns with a SKU and product name.");
                if (!seen.Add(fields[0]))
                    throw Invalid(line, "This SKU occurs more than once.");
                if (
                    !Money.TryParse(fields[2], out var amount) || PriceRules.Refuse(new(amount, "Spreadsheet import")) is not null
                )
                    throw Invalid(line, "Check the selling price. Use an amount like 12.50.");
                result.Add(new(line, fields[0], fields[1], fields[2], amount, fields[3]));
            }
        }
        catch (MalformedLineException invalid)
        {
            throw Invalid(invalid.LineNumber, "Check the quotation marks and columns.");
        }
        return result.Count > 0 ? result : throw new RuleException("MALFORMED", "Add products below the headings.");
    }

    public static RuleException Invalid(long line, string why) => new("MALFORMED", $"Row {line}. {why}");
}
