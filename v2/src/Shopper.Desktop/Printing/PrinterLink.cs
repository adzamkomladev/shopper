using System.Collections.Concurrent;
using System.Net.Sockets;
using Shopper.Desktop.Registers;

namespace Shopper.Desktop.Printing;

/// <param name="maybePrinted">
/// Some of it reached the printer. Sending it again could print it twice, so a person has to look first.
/// </param>
internal sealed class PrinterFault(string message, bool maybePrinted = false, Exception? cause = null) : Exception(message, cause)
{
    public const string HalfDone = "The printer stopped part-way. Look at the paper before you print it again.";

    public bool MaybePrinted => maybePrinted;

    public static PrinterFault Halfway(Exception? cause = null) => new(HalfDone, true, cause);
}

/// <summary>Gets bytes to a receipt printer, however it is connected.</summary>
internal static class PrinterLink
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(3);

    /// <summary>For what Windows does by itself. Longer than any receipt takes.</summary>
    private static readonly TimeSpan LongPatience = TimeSpan.FromSeconds(15);

    public static Task SendAsync(PrinterConnection to, byte[] bytes) =>
        to.Kind == "network" ? OverNetworkAsync(to.Host!, to.Port!.Value, bytes) : Waiting(to, bytes);

    private static void ByCable(PrinterConnection to, byte[] bytes)
    {
        if (!OperatingSystem.IsWindows() && to.Kind == "usb")
            throw new PrinterFault("USB printers need Windows.");
        if (!OperatingSystem.IsWindows())
            ToDevice(to.Path!, bytes);
        else if (to.Kind == "usb")
            WindowsSpooler.Print(to.PrinterName!, bytes);
        else
            WindowsSerial.Write(to.Path!, to.BaudRate!.Value, bytes);
    }

    /// <summary>
    /// Raw bytes, usually to port 9100. Done when the printer closes the line, or when it has everything and just keeps the
    /// line open, as some do.
    /// </summary>
    private static async Task OverNetworkAsync(string host, int port, byte[] bytes)
    {
        using var printer = new TcpClient { NoDelay = true };
        using var patience = new CancellationTokenSource(Patience);
        try
        {
            await printer.ConnectAsync(host, port, patience.Token);
        }
        catch (Exception off) when (off is SocketException or OperationCanceledException)
        {
            throw new PrinterFault(
                $"Cannot reach the printer at {host}:{port}. Check the address, the port and its power.",
                cause: off
            );
        }
        var everything = false;
        try
        {
            patience.CancelAfter(Patience);
            var line = printer.GetStream();
            await line.WriteAsync(bytes, patience.Token);
            printer.Client.Shutdown(SocketShutdown.Send);
            everything = true;
            patience.CancelAfter(Patience);
            while (await line.ReadAsync(new byte[256], patience.Token) > 0) { }
        }
        catch (OperationCanceledException) when (everything)
        {
            // It keeps the line open. Every byte was taken.
        }
        catch (Exception broken) when (broken is IOException or SocketException or OperationCanceledException)
        {
            throw PrinterFault.Halfway(broken);
        }
    }

    /// <summary>What each cabled printer was last given. A stuck driver cannot be stopped, only waited out.</summary>
    private static readonly ConcurrentDictionary<string, Task> Jobs = [];

    private static async Task Waiting(PrinterConnection to, byte[] bytes)
    {
        var printer = to.PrinterName ?? to.Path!;
        if (Jobs.TryGetValue(printer, out var last) && !last.IsCompleted)
            throw new PrinterFault("The printer is still busy with the last paper. Look at it before you print again.");
        var job = Jobs[printer] = Task.Run(() => ByCable(to, bytes));
        try
        {
            // A slow port needs its time: ten bits a letter, and twice that before it is called stuck.
            await job.WaitAsync(LongPatience + TimeSpan.FromSeconds(to.BaudRate is { } speed ? bytes.Length * 20.0 / speed : 0));
        }
        catch (TimeoutException stuck)
        {
            throw PrinterFault.Halfway(stuck);
        }
    }

    /// <summary>shortcut: outside Windows the port keeps the speed the computer gave it (stty). Set it here if a shop needs it.</summary>
    private static void ToDevice(string path, byte[] bytes)
    {
        FileStream port;
        try
        {
            port = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite, bufferSize: 0);
        }
        catch (Exception missing) when (missing is IOException or UnauthorizedAccessException)
        {
            throw new PrinterFault($"Nothing answers on {path}.", cause: missing);
        }
        using (port)
        {
            if (port.CanSeek)
                throw new PrinterFault($"{path} is a file, not a printer.");
            try
            {
                port.Write(bytes);
            }
            catch (IOException broken)
            {
                throw PrinterFault.Halfway(broken);
            }
        }
    }
}
