using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Shopper.Desktop.Customers;
using Shopper.Desktop.Printing;
using Shopper.Domain;
using Shopper.Domain.Receipts;
using Shopper.Tests.Support;

namespace Shopper.Tests.Rules;

/// <summary>What reaches the printer, byte for byte what v1 sends for the same receipt (print.json is v1's own output).</summary>
public sealed class PrintedBytesTests
{
    private static readonly JsonNode Data = JsonNode.Parse(File.ReadAllText(Path.Combine(Golden.Folder, "print.json")))!;

    [Fact]
    public void Every_receipt_prints_as_v1_prints_it()
    {
        Assert.All(Data["receipts"]!.AsArray(), vector =>
        {
            var receipt = vector!["receipt"].Deserialize(DomainJson.Default.ReceiptDocument)!;
            var bytes = ReceiptPrint.Encode(
                receipt,
                Text(vector, "model"),
                vector["paperMm"]!.GetValue<int>(),
                vector["reprint"]!.GetValue<bool>(),
                vector["openDrawer"]!.GetValue<bool>()
            );
            Same(vector, bytes);
        });
        Assert.Equal(29, Data["receipts"]!.AsArray().Count);
    }

    [Theory]
    [InlineData(58, 48)]
    [InlineData(80, 72)]
    public void A_signed_reprint_on_an_Xprinter_includes_the_verification_image(int paper, int stride)
    {
        var receipt = Data["receipts"]![0]!["receipt"].Deserialize(DomainJson.Default.ReceiptDocument)!;
        using var signed = JsonDocument.Parse("""{"sdcId":"TEST","counter":17,"qr":"https://evat.example.test/verify?n=1"}""");
        var copy = receipt with { Header = receipt.Header with { VatInvoice = true }, Fiscal = signed.RootElement };
        var bytes = ReceiptPrint.Encode(copy, "xprinter", paper, true, false);
        var at = bytes.AsSpan().IndexOf(new byte[] { 0x1D, 0x76, 0x30, 0 });
        Assert.True(at > 0, "Xprinter requires an ESC/POS raster image.");
        Assert.Equal(stride, BitConverter.ToUInt16(bytes, at + 4));
        var height = BitConverter.ToUInt16(bytes, at + 6);
        Assert.InRange(height, 100, stride * 8);
        var raster = bytes[(at + 8)..(at + 8 + height * stride)];
        Assert.Contains(raster, b => b != 0);
        Assert.Contains(
            "E-VAT TEST #17",
            Encoding.ASCII.GetString(bytes, at + 8 + raster.Length, bytes.Length - at - 8 - raster.Length)
        );
        if (Environment.GetEnvironmentVariable("SHOPPER_SHOTS") is { } folder)
            File.WriteAllBytes(
                Path.Combine(folder, $"print{paper}.pbm"),
                [.. Encoding.ASCII.GetBytes($"P4\n{stride * 8} {height}\n"), .. raster]
            );
    }

    [Fact]
    public void Account_slips_and_test_pages_print_as_v1_prints_them()
    {
        Assert.All(Data["slips"]!.AsArray(), vector =>
        {
            var said = vector!["slip"]!;
            var slip = new AccountSlip(
                Guid.Empty,
                DateTimeOffset.Parse(Text(said, "at") + "Z"),
                Text(said, "customerName"),
                Text(said, "method"),
                said["amount"]!.GetValue<long>(),
                said["reference"]?.GetValue<string>()
            );
            var names = new SlipNames(Text(said, "shopName"), Text(said, "registerName"), Text(said, "cashierName"));
            Same(vector, SlipPrint.Account(slip, names, Text(vector, "model"), vector["paperMm"]!.GetValue<int>()));
        });
        Assert.All(Data["tests"]!.AsArray(), vector =>
            Same(vector!, SlipPrint.Test(Text(vector!, "model"), vector!["paperMm"]!.GetValue<int>(), Text(vector, "connection")))
        );
    }

    /// <summary>A product or customer name can never carry a command to the printer.</summary>
    [Fact]
    public void Nothing_typed_into_a_name_reaches_the_printer_as_a_command() =>
        Assert.Equal("?p??GHS5 e??", EscPos.Ascii("\u001bp\0\n₵5 é🙂\u007f"));

    private static string Text(JsonNode node, string name) => node[name]!.GetValue<string>();

    private static void Same(JsonNode vector, byte[] bytes) =>
        Assert.Equal(
            Encoding.Latin1.GetString(Convert.FromBase64String(Text(vector, "bytes"))),
            Encoding.Latin1.GetString(bytes)
        );
}
