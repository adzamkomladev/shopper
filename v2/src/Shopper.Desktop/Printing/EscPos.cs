using System.Text;
using Shopper.Domain.Receipts;

namespace Shopper.Desktop.Printing;

/// <summary>What a printer model needs said differently. The models are the ones v1 supports.</summary>
internal sealed record PrinterModel(string Name, string Label, bool DrawsQr, bool CutsWithGs)
{
    public static readonly IReadOnlyList<PrinterModel> All =
    [
        new("epson", "Epson", true, true),
        new("xprinter", "Xprinter", false, true),
        new("bixolon", "Bixolon", true, false),
    ];

    public static PrinterModel Named(string name) => All.First(m => m.Name == name);

    /// <summary>Letters that fit across the paper.</summary>
    public static int Columns(int paperMm) => paperMm == 58 ? 32 : 48;
}

/// <summary>
/// The bytes a receipt printer understands. All text goes through <see cref="Ascii"/>, so nothing typed into a name can
/// give the printer an order.
/// </summary>
internal sealed class EscPos(PrinterModel model, int paperMm)
{
    private const byte Esc = 0x1B;
    private const byte Gs = 0x1D;
    private readonly List<byte> _bytes = [];

    public int Columns { get; } = PrinterModel.Columns(paperMm);

    public EscPos Start() => Send(Esc, 0x40);

    public EscPos Line(string text) => Raw(Encoding.ASCII.GetBytes(Ascii(text))).Send(0x0A);

    /// <summary>One line, cut where the paper ends.</summary>
    public EscPos Fit(string text) => Line(Cut(Ascii(text), Columns));

    /// <summary>A name on the left and a figure on the right. The figure is never the one to be cut.</summary>
    public EscPos Row(string left, string right)
    {
        var end = Cut(Ascii(right), Columns - 2);
        var width = Columns - end.Length;
        return Line(Cut(Ascii(left), width - 1).PadRight(width) + end);
    }

    public EscPos Rule() => Line(new string('-', Columns));

    public EscPos Bold(bool on) => Send(Esc, 0x45, (byte)(on ? 1 : 0));

    public EscPos Centre() => Send(Esc, 0x61, 1);

    public EscPos Left() => Send(Esc, 0x61, 0);

    public EscPos Double(bool on) => Send(Gs, 0x21, (byte)(on ? 0x11 : 0));

    public EscPos Feed(int lines) => Send(Esc, 0x64, (byte)lines);

    public EscPos OpenDrawer() => Send(Esc, 0x70, 0, 25, 250);

    public EscPos Qr(string payload)
    {
        if (!model.DrawsQr)
        {
            var stride = (byte)(Columns == 32 ? 48 : 72);
            if (FiscalCode.Thermal(payload, stride * 8) is not { } raster)
                return this;
            var height = raster.Length / stride;
            return Send(Gs, 0x76, 0x30, 0, stride, 0, (byte)height, (byte)(height >> 8)).Raw(raster);
        }
        byte[] data = [0x31, 0x50, 0x30, .. Encoding.ASCII.GetBytes(Ascii(payload))];
        return Symbol(0x31, 0x41, 0x32, 0).Symbol(0x31, 0x43, 6).Symbol(0x31, 0x45, 0x31).Symbol(data).Symbol(0x31, 0x51, 0x30);
    }

    public byte[] CutPaper()
    {
        Feed(3);
        _ = model.CutsWithGs ? Send(Gs, 0x56, 66, 0) : Send(Esc, 0x69);
        return [.. _bytes];
    }

    /// <summary>For an order with no paper to it, such as opening the drawer.</summary>
    public byte[] Bytes() => [.. _bytes];

    /// <summary>Plain letters only: accents come off, the cedi sign is spelled out, and anything else prints as "?".</summary>
    public static string Ascii(string text)
    {
        var plain = new StringBuilder(text.Length);
        foreach (var letter in text.EnumerateRunes())
            plain.Append(
                letter.Value is >= 0x20 and <= 0x7E ? letter.ToString()
                : Letters.Plain.TryGetValue(letter.Value, out var spelled) ? spelled
                : "?"
            );
        return plain.ToString();
    }

    public static string Cut(string text, int columns) => text.Length <= columns ? text : text[..columns];

    private EscPos Symbol(params byte[] body) => Send(Gs, 0x28, 0x6B, (byte)body.Length, (byte)(body.Length >> 8)).Raw(body);

    private EscPos Send(params ReadOnlySpan<byte> bytes) => Raw(bytes);

    private EscPos Raw(ReadOnlySpan<byte> bytes)
    {
        _bytes.AddRange(bytes);
        return this;
    }
}
