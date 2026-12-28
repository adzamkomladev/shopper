using Shopper.Domain;
using Shopper.Domain.Sales;

namespace Shopper.Desktop.Features;

/// <summary>The brand on both themes: the same colours the web pages use, so a cashier who moves between them is at home.</summary>
internal static class Look
{
    private const string ScanPath =
        "M4 7V5a1 1 0 0 1 1-1h2v1.6H5.6V7zM17 4h2a1 1 0 0 1 1 1v2h-1.6V5.6H17zM18.4 17H20v2a1 1 0 0 1-1 1h-2v-1.6h1.4zM5.6 17v1.4H7V20H5a1 1 0 0 1-1-1v-2zM7.4 8H9v8H7.4zM10.6 8h1.6v8h-1.6zM13.6 8h1v8h-1zM15.8 8h1.4v8h-1.4z";

    private const string ReceiptPath = "M6 3h12v18l-2-1.4-2 1.4-2-1.4-2 1.4-2-1.4L6 21zM8.5 7.2v1.6h7V7.2zM8.5 11.2v1.6h7v-1.6z";

    public static readonly VectorPath Scan = VectorPath.ParseToFit(ScanPath);
    public static readonly VectorPath Receipt = VectorPath.ParseToFit(ReceiptPath);

    public static readonly Theme Theme = Theme.Follow(
        (
            Theme.Light with
            {
                Background = Rgb(0xF2F7F7),
                Surface = Rgb(0xFFFFFF),
                Text = Rgb(0x091B1F),
                MutedText = Rgb(0x4C6064),
                Border = Rgb(0xD8E2E3),
                Field = Rgb(0xFFFFFF),
                FieldBorder = Rgb(0x7E9093),
                Error = Rgb(0xBE2323),
                Success = Rgb(0x1A7244),
                FontSize = 15,
                SmallSize = 14,
                CaptionSize = 13,
                Radius = 8,
            }
        ).WithAccent(Rgb(0x155058)) with
        {
            Selection = Rgb(0xDDF0F1),
        },
        (
            Theme.Dark with
            {
                Background = Rgb(0x081314),
                Surface = Rgb(0x0F1C1E),
                RaisedSurface = Rgb(0x182729),
                Knob = Rgb(0x2C4347),
                Track = Rgb(0x2C4347),
                Text = Rgb(0xEFF5F5),
                MutedText = Rgb(0x9BADB0),
                Border = Rgb(0x253537),
                Field = Rgb(0x0F1C1E),
                FieldBorder = Rgb(0x66787B),
                Error = Rgb(0xFB8D87),
                Success = Rgb(0x6BD399),
                FontSize = 15,
                SmallSize = 14,
                CaptionSize = 13,
                Radius = 8,
            }
        ).WithAccent(Rgb(0x74CBD0)) with
        {
            Selection = Rgb(0x15353A),
        }
    );

    /// <summary>What goes into a money box: "45.50", with no commas to trip over while editing.</summary>
    public static string Typed(long amount) => Money.ToDecimal(amount).Replace(",", "", StringComparison.Ordinal);

    public static string Each(string unit) => unit == "each" ? "each" : $"per {unit}";

    /// <summary>How a payment is named on screens and receipts.</summary>
    public static string PaidBy(string kind) =>
        kind switch
        {
            TenderKinds.Cash => "Cash",
            TenderKinds.Card => "Card",
            TenderKinds.Momo => "MoMo",
            TenderKinds.Credit => "On account",
            _ => "Points",
        };

    private static ColorF Rgb(uint colour) => ColorF.FromRgb(colour);
}
