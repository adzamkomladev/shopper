using System.Text;
using Shopper.Desktop.Printing;
using Shopper.Desktop.Registers;

namespace Shopper.Desktop.Devices;

/// <summary>Epson DM-D, two 20-column lines. A busy port needs only the latest waiting basket.</summary>
public sealed class PoleDisplay(Action changed)
{
    private readonly object _gate = new();
    private PrinterConnection? _port;
    private byte[]? _latest;
    private byte[]? _pending;
    private Task? _writing;

    public DeviceState State { get; private set; }

    internal Task ConnectAsync(SerialDevice? display)
    {
        lock (_gate)
        {
            var port = display is null ? null : new PrinterConnection("serial", Path: display.Path, BaudRate: display.BaudRate);
            if (port == _port)
                return Task.CompletedTask;
            _port = port;
            _pending = port is null ? null : _latest;
            if (_pending is not null)
                _writing ??= Task.Run(WriteAsync);
            State = display is null ? DeviceState.None : DeviceState.Connecting;
            return _writing ?? Task.CompletedTask;
        }
    }

    public Task ShowAsync(string first, string second = "")
    {
        lock (_gate)
        {
            _latest = [0x1b, 0x40, 0x0c, 0x1f, 0x24, 1, 1, .. Row(first), 0x1f, 0x24, 1, 2, .. Row(second)];
            if (_port is null)
                return Task.CompletedTask;
            _pending = _latest;
            return _writing ??= Task.Run(WriteAsync);
        }
    }

    private static byte[] Row(string text) => Encoding.ASCII.GetBytes(EscPos.Cut(EscPos.Ascii(text), 20).PadRight(20));

    // A reconnected display should show the basket even if no more goods are scanned.
    private async Task RetryAsync(PrinterConnection port, byte[] frame)
    {
        await Task.Delay(TimeSpan.FromSeconds(3));
        lock (_gate)
        {
            if (!ReferenceEquals(port, _port) || frame != _latest)
                return;
            _pending = frame;
            _writing ??= Task.Run(WriteAsync);
        }
    }

    private async Task WriteAsync()
    {
        while (true)
        {
            PrinterConnection port;
            byte[] frame;
            lock (_gate)
            {
                if (_pending is null || _port is null)
                {
                    _writing = null;
                    return;
                }
                (port, frame, _pending) = (_port, _pending, null);
            }
            var state = DeviceState.Connected;
            try
            {
                await PrinterLink.SendAsync(port, frame);
            }
            catch (PrinterFault)
            {
                state = DeviceState.Lost;
                _ = RetryAsync(port, frame);
            }
            lock (_gate)
            {
                if (port != _port || State == state)
                    continue;
                State = state;
            }
            changed();
        }
    }
}
