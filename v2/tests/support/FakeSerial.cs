using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Shopper.Tests.Support;

/// <summary>A device on a serial cable: a real terminal line of this computer, under a name that stays when it is unplugged.</summary>
public sealed class FakeSerial : IDisposable
{
    /// <summary>Kept from the boxes other tests start: a line one of them still held would never look unplugged.</summary>
    private const int ReadWriteNoTerminal = 0x80102;
    private readonly string _folder = Directory.CreateTempSubdirectory("shopper-serial-").FullName;
    private FileStream? _device;

    public FakeSerial() => PlugIn();

    public string Path => System.IO.Path.Combine(_folder, "port");

    public void PlugIn()
    {
        var line = posix_openpt(ReadWriteNoTerminal);
        var name = new byte[128];
        if (line < 0 || grantpt(line) != 0 || unlockpt(line) != 0 || ptsname_r(line, name, name.Length) != 0)
            throw new IOException("This computer gives no terminal line.");
        File.CreateSymbolicLink(Path, Encoding.ASCII.GetString(name).TrimEnd('\0'));
        _device = new FileStream(new SafeFileHandle(line, ownsHandle: true), FileAccess.ReadWrite, bufferSize: 0);
    }

    public void Unplug()
    {
        File.Delete(Path);
        _device?.Dispose();
        _device = null;
    }

    public void Send(string text) => _device!.Write(Encoding.Latin1.GetBytes(text));

    public async Task AssertSpeedAsync(int baud)
    {
        // GNU and uutils both report the speed first. Only GNU accepts the separate "speed" argument.
        var start = new ProcessStartInfo("stty", ["-F", Path]) { RedirectStandardOutput = true };
        start.Environment["LC_ALL"] = "C";
        using var check = Process.Start(start)!;
        var speed = await check.StandardOutput.ReadToEndAsync();
        await check.WaitForExitAsync();
        Assert.Equal(0, check.ExitCode);
        Assert.StartsWith($"speed {baud} baud;", speed);
    }

    public string Frame()
    {
        var bytes = new byte[51];
        _device!.ReadExactly(bytes);
        return Encoding.ASCII.GetString(bytes);
    }

    public (string, string) Rows()
    {
        var data = Frame();
        return (data[7..27].TrimEnd(), data[31..].TrimEnd());
    }

    /// <summary>A scale says its weight several times a second.</summary>
    public void Weigh(string line)
    {
        for (var i = 0; i < 3; i++)
            Send(line + "\r\n");
    }

    public void Dispose()
    {
        Unplug();
        Directory.Delete(_folder, recursive: true);
    }

#pragma warning disable SYSLIB1054, IDE1006, CA2101 // Four plain C calls, for tests only.
    [DllImport("libc")]
    private static extern int posix_openpt(int flags);

    [DllImport("libc")]
    private static extern int grantpt(int line);

    [DllImport("libc")]
    private static extern int unlockpt(int line);

    [DllImport("libc")]
    private static extern int ptsname_r(int line, byte[] name, nint length);
#pragma warning restore SYSLIB1054, IDE1006, CA2101
}
