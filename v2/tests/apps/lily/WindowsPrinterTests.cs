using Shopper.Desktop.Printing;
using Shopper.Desktop.Registers;

namespace Shopper.Tests.Tills;

/// <summary>
/// The calls into Windows' own print queue and COM ports, which nothing else here reaches. SHOPPER_PRINTER and SHOPPER_COM
/// name a real printer or port to send a test page to.
/// </summary>
public sealed class WindowsPrinterTests
{
    [Fact]
    public async Task Windows_lists_its_printers_and_a_wrong_name_or_port_is_a_reason_and_not_a_crash()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Needs Windows.");
        var (printers, ports) = await PrintDesk.FindAsync();
        TestContext.Current.SendDiagnosticMessage($"Printers: {string.Join(", ", printers)}. Ports: {string.Join(", ", ports)}.");
        Assert.All(printers, name => Assert.NotEmpty(name));

        var usb = await RefusedAsync(new("usb", PrinterName: "No such printer"));
        Assert.Contains("No such printer", usb.Message, StringComparison.Ordinal);
        var serial = await RefusedAsync(new("serial", Path: "COM77", BaudRate: 9_600));
        Assert.Contains("COM77", serial.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_test_page_goes_out_whole()
    {
        var to = Environment.GetEnvironmentVariable("SHOPPER_PRINTER") is { } printer
            ? new PrinterConnection("usb", PrinterName: printer)
            : new PrinterConnection("serial", Path: Environment.GetEnvironmentVariable("SHOPPER_COM"), BaudRate: 115_200);
        Assert.SkipWhen(!OperatingSystem.IsWindows() || to is { PrinterName: null, Path: null }, "Needs a printer on Windows.");
        await PrinterLink.SendAsync(to, SlipPrint.Test("epson", 80, to.Describe()));
    }

    /// <summary>Nothing was sent, so trying again cannot print twice.</summary>
    private static async Task<PrinterFault> RefusedAsync(PrinterConnection to)
    {
        var fault = await Assert.ThrowsAsync<PrinterFault>(() => PrinterLink.SendAsync(to, [0x1B, 0x40]));
        Assert.False(fault.MaybePrinted);
        return fault;
    }
}
