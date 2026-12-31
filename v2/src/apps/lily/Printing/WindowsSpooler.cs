using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Shopper.Desktop.Printing;

/// <summary>Raw bytes through Windows' own print queue: how a USB receipt printer is reached without its driver redrawing the page.</summary>
[SupportedOSPlatform("windows")]
internal static partial class WindowsSpooler
{
    private const int LocalAndConnected = 0x2 | 0x4;

    /// <summary>The printers Windows knows, for a list to choose from.</summary>
    public static IReadOnlyList<string> Installed()
    {
        _ = EnumPrinters(LocalAndConnected, null, 4, 0, 0, out var size, out _);
        if (size == 0)
            return [];
        var memory = Marshal.AllocHGlobal(size);
        try
        {
            return EnumPrinters(LocalAndConnected, null, 4, memory, size, out _, out var count)
                ?
                [
                    .. Enumerable
                        .Range(0, count)
                        .Select(i => Marshal.PtrToStructure<Listed>(memory + i * Marshal.SizeOf<Listed>()).Name)
                        .Select(name => Marshal.PtrToStringUni(name) ?? ""),
                ]
                : [];
        }
        finally
        {
            Marshal.FreeHGlobal(memory);
        }
    }

    public static void Print(string printer, byte[] bytes)
    {
        if (!OpenPrinter(printer, out var handle, 0))
            throw new PrinterFault($"Windows has no printer called “{printer}”.", cause: new Win32Exception());
        var (name, raw) = (Marshal.StringToHGlobalUni("Shopper receipt"), Marshal.StringToHGlobalUni("RAW"));
        try
        {
            var job = new Job { Name = name, Type = raw };
            if (StartDocPrinter(handle, 1, in job) == 0)
                throw new PrinterFault($"Windows could not print to “{printer}”.", cause: new Win32Exception());
            if (
                StartPagePrinter(handle)
                && WritePrinter(handle, bytes, bytes.Length, out var written)
                && written == bytes.Length
                && EndPagePrinter(handle)
                && EndDocPrinter(handle)
            )
                return;
            var cause = new Win32Exception();
            _ = AbortPrinter(handle);
            throw PrinterFault.Halfway(cause);
        }
        finally
        {
            _ = ClosePrinter(handle);
            Marshal.FreeHGlobal(name);
            Marshal.FreeHGlobal(raw);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Job
    {
        public nint Name;
        public nint Output;
        public nint Type;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Listed
    {
        public nint Name;
        public nint Server;
        public uint Attributes;
    }

    [LibraryImport(
        "winspool.drv",
        EntryPoint = "EnumPrintersW",
        SetLastError = true,
        StringMarshalling = StringMarshalling.Utf16
    )]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool EnumPrinters(
        int which,
        string? name,
        int level,
        nint into,
        int size,
        out int needed,
        out int count
    );

    [LibraryImport("winspool.drv", EntryPoint = "OpenPrinterW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool OpenPrinter(string name, out nint printer, nint defaults);

    [LibraryImport("winspool.drv", EntryPoint = "StartDocPrinterW", SetLastError = true)]
    private static partial int StartDocPrinter(nint printer, int level, in Job job);

    [LibraryImport("winspool.drv", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool StartPagePrinter(nint printer);

    [LibraryImport("winspool.drv", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool WritePrinter(nint printer, byte[] bytes, int count, out int written);

    [LibraryImport("winspool.drv", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool EndPagePrinter(nint printer);

    [LibraryImport("winspool.drv", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool EndDocPrinter(nint printer);

    [LibraryImport("winspool.drv", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AbortPrinter(nint printer);

    [LibraryImport("winspool.drv", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ClosePrinter(nint printer);
}
