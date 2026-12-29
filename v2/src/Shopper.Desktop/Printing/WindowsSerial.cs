using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace Shopper.Desktop.Printing;

/// <summary>
/// A COM port: eight data bits, no parity, no flow control, as v1 does. A printer's is opened for one job, a scanner's or a
/// scale's for as long as it is listened to.
/// </summary>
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
        // A letter takes ten bits. Twice that time and five seconds more, and the printer is not listening.
        using var handle = Open(port, speed, new Patience { WriteTotal = (uint)(5_000 + bytes.Length * 20_000L / speed) });
        if (!WriteFile(handle, bytes, bytes.Length, out var written, 0) || written != bytes.Length || !FlushFileBuffers(handle))
            throw PrinterFault.Halfway(new Win32Exception());
    }

    /// <summary>Opens a scanner's or a scale's port. A read gives what is there at once, and waits a moment for the first letter.</summary>
    public static SafeFileHandle Listen(string port, int speed, int milliseconds) =>
        Open(
            port,
            speed,
            new Patience
            {
                ReadInterval = uint.MaxValue,
                ReadPerByte = uint.MaxValue,
                ReadTotal = (uint)milliseconds,
            }
        );

    /// <summary>What has arrived, or 0 when nothing did in time. Throws when the port is gone.</summary>
    public static int Read(SafeFileHandle port, byte[] into) =>
        ReadFile(port, into, into.Length, out var count, 0)
            ? count
            : throw new IOException("The device was unplugged.", new Win32Exception());

    private static SafeFileHandle Open(string port, int speed, Patience patience)
    {
        // The long form also opens COM10 and above.
        var handle = CreateFile($@"\\.\{port}", ReadAndWrite, 0, 0, OpenExisting, 0, 0);
        if (handle.IsInvalid)
            throw new PrinterFault($"Nothing answers on {port}.", cause: new Win32Exception());
        var line = new Line { Length = (uint)Marshal.SizeOf<Line>() };
        if (
            GetCommState(handle, ref line)
            && BuildCommDCB($"baud={speed} parity=N data=8 stop=1 xon=off odsr=off octs=off dtr=on rts=on idsr=off", ref line)
            && SetCommState(handle, in line)
            && SetCommTimeouts(handle, in patience)
        )
            return handle;
        var why = new Win32Exception();
        handle.Dispose();
        throw new PrinterFault($"{port} does not work at that speed.", cause: why);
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
    private static partial bool ReadFile(SafeFileHandle port, [Out] byte[] into, int most, out int count, nint overlapped);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool FlushFileBuffers(SafeFileHandle port);
}
