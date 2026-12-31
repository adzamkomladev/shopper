using System.Text;
using Net.Codecrete.QrCodeGenerator;

namespace Shopper.Domain.Receipts;

/// <summary>PDF base fonts need no installed font files or desktop runtime. All offsets are ASCII byte counts.</summary>
public sealed class PdfPaper
{
    private const int Columns = 39;
    private readonly List<string> _lines = [];

    public void Rule() => Line(new string('-', Columns));

    public void Amount(string label, long value, bool bold = false)
    {
        var amount = Money.ToDecimal(value);
        if (label.Length + amount.Length >= Columns)
        {
            Line(label, bold);
            label = "";
        }
        Line(label + amount.PadLeft(Columns - label.Length), bold);
    }

    public void Line(string? text, bool bold = false)
    {
        if (string.IsNullOrEmpty(text))
            return;
        var clean = text.Replace("₵", "S").TrimEnd();
        while (clean.Length > 0)
        {
            var width = Math.Min(Columns, clean.Length);
            if (width < clean.Length && clean.LastIndexOf(' ', width) is > 12 and var space)
                width = space;
            var encoded = new StringBuilder();
            foreach (var ch in clean[..width])
            {
                if (ch is '(' or ')' or '\\')
                    encoded.Append('\\');
                if (ch is >= ' ' and <= '~')
                    encoded.Append(ch);
                else if (ch is >= ' ' and <= 'ÿ')
                    encoded.Append('\\').Append(Convert.ToString(ch, 8));
                else
                    encoded.Append(char.IsWhiteSpace(ch) ? ' ' : '?');
            }
            _lines.Add($"/{(bold ? "B" : "R")} 8.5 Tf ({encoded}) Tj T*");
            clean = clean[width..].TrimStart();
        }
    }

    public byte[] Finish() => Finish(null);

    internal byte[] Finish(QrCode? code)
    {
        var pdf = new StringBuilder("%PDF-1.4\n");
        var offsets = new List<int>();
        void Object(string value)
        {
            offsets.Add(pdf.Length);
            pdf.Append($"{offsets.Count} 0 obj\n{value}\nendobj\n");
        }
        var pages = _lines.Chunk(60).ToArray();
        var kids = string.Join(' ', Enumerable.Range(0, pages.Length).Select(i => $"{5 + i * 2} 0 R"));
        Object("<< /Type /Catalog /Pages 2 0 R >>");
        Object($"<< /Type /Pages /Kids [{kids}] /Count {pages.Length} >>");
        foreach (var face in new[] { "Courier", "Courier-Bold" })
            Object($"<< /Type /Font /Subtype /Type1 /BaseFont /{face} /Encoding /WinAnsiEncoding >>");
        foreach (var lines in pages)
        {
            var qr = code is not null && lines == pages[^1] ? Symbol(code) : "";
            var height = lines.Length * 12 + 30 + (qr.Length > 0 ? 132 : 0);
            Object(
                $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 228 {height}] "
                    + $"/Resources << /Font << /R 3 0 R /B 4 0 R >> >> /Contents {offsets.Count + 2} 0 R >>"
            );
            var body = $"BT 12 TL 14 {height - 20} Td\n{string.Join('\n', lines)}\nET\n{qr}";
            Object($"<< /Length {body.Length} >>\nstream\n{body}endstream");
        }
        var start = pdf.Length;
        pdf.Append($"xref\n0 {offsets.Count + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets)
            pdf.Append($"{offset:D10} 00000 n \n");
        pdf.Append($"trailer\n<< /Size {offsets.Count + 1} /Root 1 0 R >>\nstartxref\n{start}\n%%EOF\n");
        return Encoding.ASCII.GetBytes(pdf.ToString());
    }

    // A one-bit inline image stays sharp on a narrow printer. PDF scans each row left to right, high bit first.
    private static string Symbol(QrCode code)
    {
        var width = code.Size + 8;
        var data = FiscalCode.Raster(code, width);
        return $"q 132 0 0 132 48 10 cm\nBI /W {width} /H {width} /CS /G /BPC 1 /D [1 0] /F /ASCIIHexDecode ID\n"
            + Convert.ToHexString(data)
            + ">\nEI\nQ\n";
    }
}
