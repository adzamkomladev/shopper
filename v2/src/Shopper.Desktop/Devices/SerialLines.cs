using System.Text;
using Microsoft.Win32.SafeHandles;
using Shopper.Desktop.Printing;
using Shopper.Desktop.Registers;

namespace Shopper.Desktop.Devices;

public enum DeviceState
{
    /// <summary>This till has none.</summary>
    None,
    Connecting,
    Connected,
    Lost,
}

/// <summary>
/// Listens to a serial port, a line at a time. An unplugged device is tried again every two seconds, as v1 does. Everything
/// is told on the listener's own thread.
/// </summary>
/// <param name="quiet">Nothing was said for a moment.</param>
internal sealed class SerialLines(SerialDevice device, Action<string> heard, Action quiet, Action<DeviceState> told)
    : IAsyncDisposable
{
    private const int Moment = 200;
    private const int LongestLine = 256;
    private static readonly TimeSpan Again = TimeSpan.FromSeconds(2);

    private readonly CancellationTokenSource _stop = new();
    private readonly StringBuilder _line = new();
    private bool _tooLong;
    private Task _running = Task.CompletedTask;

    public void Start() => _running = Task.Factory.StartNew(Run, TaskCreationOptions.LongRunning);

    private void Run()
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                using var port = Open();
                told(DeviceState.Connected);
                Listen(port);
            }
            catch (Exception gone) when (gone is IOException or PrinterFault)
            {
                told(DeviceState.Lost);
                _stop.Token.WaitHandle.WaitOne(Again);
            }
        }
    }

    private void Listen(SafeFileHandle port)
    {
        // What the last connection left half said is not the start of anything.
        _line.Clear();
        _tooLong = false;
        var bytes = new byte[256];
        while (!_stop.IsCancellationRequested)
        {
            var count = OperatingSystem.IsWindows() ? WindowsSerial.Read(port, bytes) : UnixSerial.Read(port, bytes, Moment);
            if (count == 0)
                quiet();
            foreach (var letter in bytes.AsSpan(0, count))
                Take((char)letter);
        }
    }

    private void Take(char letter)
    {
        if (letter is '\r' or '\n')
        {
            var line = _line.ToString().Trim();
            // Cut short, a long line could read as another product.
            if (line.Length > 0 && !_tooLong)
                heard(line);
            _line.Clear();
            _tooLong = false;
        }
        else if (_line.Length == LongestLine)
            _tooLong = true;
        // Some devices put control letters around what they say.
        else if (!char.IsControl(letter))
            _line.Append(letter);
    }

    private SafeFileHandle Open() =>
        OperatingSystem.IsWindows()
            ? WindowsSerial.Listen(device.Path, device.BaudRate, Moment)
            : UnixSerial.Open(device.Path, device.BaudRate);

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        await _running;
        _stop.Dispose();
    }
}
