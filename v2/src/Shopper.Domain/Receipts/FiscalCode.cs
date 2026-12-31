using System.Text;
using Net.Codecrete.QrCodeGenerator;

namespace Shopper.Domain.Receipts;

/// <summary>The QR payload is the exact string from the SDC. Keep oversized historical marks printable as text.</summary>
public static class FiscalCode
{
    public static string? Image(string? text) =>
        Encode(text) is { } code
            ? "data:image/png;base64," + Convert.ToBase64String(code.ToPngBitmap(border: 4, scale: 4))
            : null;

    /// <summary>A full-width one-bit image for receipt printers without native QR support.</summary>
    public static byte[]? Thermal(string text, int dots)
    {
        if (Encode(text) is not { } code)
            return null;
        var scale = Math.Min(6, dots / (code.Size + 8));
        return Raster(code, dots, scale);
    }

    // PDF and ESC/POS use the same scan order, high bit first. Leave a quiet zone of four modules.
    internal static byte[] Raster(QrCode code, int width, int scale = 1)
    {
        var height = (code.Size + 8) * scale;
        var left = (width - code.Size * scale) / 2;
        var stride = (width + 7) / 8;
        var data = new byte[height * stride];
        for (var y = 0; y < code.Size * scale; y++)
        for (var x = 0; x < code.Size * scale; x++)
            if (code.GetModule(x / scale, y / scale))
                data[(y + 4 * scale) * stride + (left + x) / 8] |= (byte)(128 >> ((left + x) % 8));
        return data;
    }

    internal static QrCode? Encode(string? text) =>
        string.IsNullOrEmpty(text) || Encoding.UTF8.GetByteCount(text) > 2048 ? null : QrCode.EncodeText(text, QrCode.Ecc.Medium);
}
