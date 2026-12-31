using System.IO.Compression;
using System.Xml;
using System.Xml.Linq;
using Shopper.Domain;

namespace Shopper.Application.Management;

/// <summary>Read values from the first sheet only. Never open external links or evaluate formulas.</summary>
internal static class Workbook
{
    internal const string Prefix = "data:application/vnd.openxmlformats-officedocument.spreadsheetml.sheet;base64,";
    private static readonly XNamespace Sheet = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace Rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";

    public static List<string[]> Read(string input)
    {
        try
        {
            var bytes = Convert.FromBase64String(input[Prefix.Length..]);
            if (bytes.Length > 1_048_576)
                throw Invalid();
            using var book = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
            var first = Part(book, "xl/workbook.xml").Descendants(Sheet + "sheet").FirstOrDefault();
            var id = (string?)first?.Attribute(Rel + "id") ?? throw Invalid();
            var link = Part(book, "xl/_rels/workbook.xml.rels").Elements().FirstOrDefault(e => (string?)e.Attribute("Id") == id);
            var target = (string?)link?.Attribute("Target") ?? throw Invalid();
            var path = target.StartsWith('/') ? target[1..] : "xl/" + target;
            if (
                !path.StartsWith("xl/worksheets/", StringComparison.Ordinal)
                || path.Contains("..")
                || link!.Attribute("TargetMode") != null
            )
                throw Invalid();
            var shared = book.GetEntry("xl/sharedStrings.xml") is null
                ? []
                : Part(book, "xl/sharedStrings.xml").Elements(Sheet + "si").Select(Text).ToArray();
            var result = new List<string[]>();
            var budget = 50000;
            var data = Part(book, path).Element(Sheet + "sheetData") ?? throw Invalid();
            foreach (var row in data.Elements(Sheet + "row"))
            {
                var cells = new List<string>();
                foreach (var cell in row.Elements(Sheet + "c"))
                {
                    if (cell.Element(Sheet + "f") != null)
                        throw new RuleException("MALFORMED", "Paste formulas as values before importing the workbook.");
                    var column = 0;
                    foreach (var c in (string?)cell.Attribute("r") ?? "")
                    {
                        if (!char.IsAsciiLetterUpper(c))
                            break;
                        column = column * 26 + c - 'A' + 1;
                        if (column > 50)
                            throw Invalid();
                    }
                    if (column <= cells.Count)
                        throw Invalid();
                    while (cells.Count < column - 1)
                        cells.Add("");
                    var raw = cell.Element(Sheet + "v")?.Value ?? "";
                    var value = (string?)cell.Attribute("t") switch
                    {
                        "s" when int.TryParse(raw, out var index) && index >= 0 && index < shared.Length => shared[index],
                        "inlineStr" => Text(cell),
                        null or "n" or "str" or "b" => raw,
                        _ => throw Invalid(),
                    };
                    budget -= value.Length;
                    if (budget < 0)
                        throw Invalid();
                    cells.Add(value.Trim());
                }
                if (cells.Any(c => c.Length > 0))
                    result.Add([.. cells]);
                if (result.Count > 110)
                    throw Invalid();
            }
            return result;
        }
        catch (Exception ex) when (ex is FormatException or IOException or InvalidDataException or XmlException)
        {
            throw Invalid();
        }
    }

    private static XElement Part(ZipArchive book, string path)
    {
        var entry = book.GetEntry(path) ?? throw Invalid();
        if (entry.Length > 2_097_152)
            throw Invalid();
        using var stream = entry.Open();
        using var reader = XmlReader.Create(
            stream,
            new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersInDocument = 2_097_152,
            }
        );
        return XElement.Load(reader);
    }

    private static string Text(XElement cell) => string.Concat(cell.Descendants(Sheet + "t").Select(t => t.Value));

    private static RuleException Invalid() =>
        new(
            "MALFORMED",
            "Check the Excel workbook. Use a first sheet with up to 100 products, 50,000 characters and a file no larger than 1 MiB."
        );
}
