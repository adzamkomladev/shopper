using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace Shopper.Desktop.Printing;

/// <summary>A printer on a COM port: opened for one job, eight data bits, no parity, no flow control, as v1 does.</summary>
[SupportedOSPlatform("windows")]
internal static partial class WindowsSerial
{
    private const uint ReadAndWrite = 0xC0000000;
    private const uint OpenExisting = 3;

    public static IReadOnlyList<string> Ports()
    {
        using var known = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DEVICEMAP\SERIALCOMM");
        return [.. (known?.GetValueNames() ?? []).Select(n => known!.GetValue(n)).OfType<string>().Order()];
    }

    public static void Write(string port, int speed, byte[] bytes)
    {
        // The long form also opens COM10 and above.
        using var handle = CreateFile($@"\\.\{port}", ReadAndWrite, 0, 0, OpenExisting, 0, 0);
        if (handle.IsInvalid)
            throw new PrinterFault($"Nothing answers on {port}.", cause: new Win32Exception());
        var line = new Line { Length = (uint)Marshal.SizeOf<Line>() };
        // A letter takes ten bits. Twice that time and five seconds more, and the printer is not listening.
        var patience = new Patience { WriteTotal = (uint)(5_000 + bytes.Length * 20_000L / speed) };
        if (
            !GetCommState(handle, ref line)
            || !BuildCommDCB($"baud={speed} parity=N data=8 stop=1 xon=off odsr=off octs=off dtr=on rts=on idsr=off", ref line)
            || !SetCommState(handle, in line)
            || !SetCommTimeouts(handle, in patience)
        )
            throw new PrinterFault($"{port} does not work at that speed.", cause: new Win32Exception());
        if (!WriteFile(handle, bytes, bytes.Length, out var written, 0) || written != bytes.Length || !FlushFileBuffers(handle))
            throw PrinterFault.Halfway(new Win32Exception());
    }

    /// <summary>Windows' DCB. Only its size and speed are named here; the rest is Windows' to fill in.</summary>
    [StructLayout(LayoutKind.Sequential, Size = 28)]
    private struct Line
    {
        public uint Length;
        public uint Speed;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Patience
    {
        public uint ReadInterval;
        public uint ReadPerByte;
        public uint ReadTotal;
        public uint WritePerByte;
        public uint WriteTotal;
    }

    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial SafeFileHandle CreateFile(
        string path,
        uint access,
        uint share,
        nint security,
        uint how,
        uint flags,
        nint template
    );

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetCommState(SafeFileHandle port, ref Line line);

    [LibraryImport(
        "kernel32.dll",
        EntryPoint = "BuildCommDCBW",
        SetLastError = true,
        StringMarshalling = StringMarshalling.Utf16
    )]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool BuildCommDCB(string how, ref Line line);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetCommState(SafeFileHandle port, in Line line);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetCommTimeouts(SafeFileHandle port, in Patience patience);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool WriteFile(SafeFileHandle port, byte[] bytes, int count, out int written, nint overlapped);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool FlushFileBuffers(SafeFileHandle port);
}
