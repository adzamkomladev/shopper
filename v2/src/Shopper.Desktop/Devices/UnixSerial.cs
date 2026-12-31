using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Shopper.Desktop.Devices;

/// <summary>A serial line on Linux: eight data bits, no parity, and nothing in between that changes or echoes a letter.</summary>
internal static partial class UnixSerial
{
    // Never inherit a terminal. Reads use poll, writes must wait as the printer empties its buffer.
    private const int NoTerminal = 0x80000 | 0x100;
    private const int ReadNonBlocking = 0x800;
    private const int WriteOnly = 1;
    private const short Readable = 1;

    /// <summary>Where glibc keeps the control flags, and the two that say: read, and ignore the modem's wires.</summary>
    private const int ControlFlags = 8;
    private const int ReadWithoutModem = 0x80 | 0x800;

    public static SafeFileHandle Open(string path, int speed, bool write = false)
    {
        var port = open(path, NoTerminal | (write ? WriteOnly : ReadNonBlocking));
        // Larger than any termios there is.
        var line = new byte[256];
        if (!port.IsInvalid && tcgetattr(port, line) == 0)
        {
            cfmakeraw(line);
            line[ControlFlags] |= ReadWithoutModem & 0xFF;
            line[ControlFlags + 1] |= ReadWithoutModem >> 8;
            if (cfsetspeed(line, (uint)speed) == 0 && tcsetattr(port, 0, line) == 0)
                return port;
        }
        port.Dispose();
        throw new IOException($"Nothing answers on {path}.");
    }

    /// <summary>What has arrived, or 0 when nothing did in time. Throws when the line is gone.</summary>
    public static int Read(SafeFileHandle port, byte[] into, int milliseconds)
    {
        var held = false;
        try
        {
            port.DangerousAddRef(ref held);
            var asked = new Asked { File = (int)port.DangerousGetHandle(), Events = Readable };
            if (poll(ref asked, 1, milliseconds) <= 0)
                return 0;
            var count = (asked.Seen & Readable) != 0 ? read(port, into, into.Length) : 0;
            return count > 0 ? (int)count : throw new IOException("The device was unplugged.");
        }
        finally
        {
            if (held)
                port.DangerousRelease();
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Asked
    {
        public int File;
        public short Events;
        public short Seen;
    }

#pragma warning disable IDE1006 // C's own names.
    [LibraryImport("libc", StringMarshalling = StringMarshalling.Utf8)]
    private static partial SafeFileHandle open(string path, int how);

    [LibraryImport("libc")]
    private static partial int tcgetattr(SafeFileHandle port, [In, Out] byte[] line);

    [LibraryImport("libc")]
    private static partial void cfmakeraw([In, Out] byte[] line);

    [LibraryImport("libc")]
    private static partial int cfsetspeed([In, Out] byte[] line, uint speed);

    [LibraryImport("libc")]
    private static partial int tcsetattr(SafeFileHandle port, int when, byte[] line);

    [LibraryImport("libc")]
    private static partial int poll(ref Asked asked, nuint count, int milliseconds);

    [LibraryImport("libc")]
    private static partial nint read(SafeFileHandle port, [Out] byte[] into, nint count);
#pragma warning restore IDE1006
}
