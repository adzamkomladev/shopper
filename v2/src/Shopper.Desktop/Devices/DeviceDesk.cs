using Shopper.Desktop.Registers;

namespace Shopper.Desktop.Devices;

/// <summary>The scanner and the scale on this till's serial ports, and whether the customer has a screen.</summary>
public sealed class DeviceDesk : IAsyncDisposable
{
    /// <summary>A scale repeats itself several times a second. After this long without a word its weight is old.</summary>
    private const long Old = 1_000;

    private readonly SemaphoreSlim _turn = new(1, 1);
    private (SerialDevice? Device, SerialLines? Lines) _scanner;
    private (SerialDevice? Device, SerialLines? Lines) _scale;
    private ScaleReading? _before;
    private volatile ScaleReading? _weight;
    private long _heardAt;
    private bool _closed;

    public DeviceDesk() => Display = new PoleDisplay(() => Changed?.Invoke());

    public PoleDisplay Display { get; }
    public DeviceState Scanner { get; private set; }
    public DeviceState Scale { get; private set; }
    public bool CustomerScreen { get; private set; }

    /// <summary>What is on the scale now, or null when it says nothing.</summary>
    public ScaleReading? Weight => _weight;

    /// <summary>Raised on any thread, with one whole code.</summary>
    public event Action<string>? Scanned;

    /// <summary>Raised on any thread when a device, the weight or the customer's screen changes.</summary>
    public event Action? Changed;

    /// <summary>Opens what the settings name and lets go of the rest. A device that did not change is left alone.</summary>
    public async Task ApplyAsync(RegisterSettings settings)
    {
        await _turn.WaitAsync();
        try
        {
            if (_closed)
                return;
            await UseAsync(settings);
        }
        finally
        {
            _turn.Release();
        }
        Changed?.Invoke();
    }

    private async Task UseAsync(RegisterSettings settings)
    {
        CustomerScreen = settings.CustomerScreen;
        var (scanner, scale) = (_scanner.Device != settings.Scanner, _scale.Device != settings.Scale);
        // Both go before either comes: they may have swapped ports.
        if (scanner && _scanner.Lines is { } oldScanner)
            await oldScanner.DisposeAsync();
        if (scale && _scale.Lines is { } oldScale)
            await oldScale.DisposeAsync();
        await Display.ConnectAsync(settings.Display);
        if (scanner)
        {
            Scanner = settings.Scanner is null ? DeviceState.None : DeviceState.Connecting;
            _scanner = (settings.Scanner, Listen(settings.Scanner, code => Scanned?.Invoke(code), () => { }, TellScanner));
        }
        if (scale)
        {
            (_before, _weight) = (null, null);
            Scale = settings.Scale is null ? DeviceState.None : DeviceState.Connecting;
            _scale = (settings.Scale, Listen(settings.Scale, Weigh, Forget, TellScale));
        }
    }

    private static SerialLines? Listen(SerialDevice? device, Action<string> heard, Action quiet, Action<DeviceState> told)
    {
        if (device is null)
            return null;
        var lines = new SerialLines(device, heard, quiet, told);
        lines.Start();
        return lines;
    }

    private void TellScanner(DeviceState state)
    {
        if (Scanner == state)
            return;
        Scanner = state;
        Changed?.Invoke();
    }

    private void TellScale(DeviceState state)
    {
        (_before, _weight) = (null, null);
        if (Scale == state)
            return;
        Scale = state;
        Changed?.Invoke();
    }

    private void Weigh(string line)
    {
        if (ScaleReading.Parse(line) is not { } reading)
        {
            Forget();
            return;
        }
        // The line has no check digit, so a weight is believed when it is said twice.
        var believed = reading.State != ScaleState.Steady || reading == _before;
        (_before, _heardAt) = (reading, Environment.TickCount64);
        Show(believed ? reading : reading with { State = ScaleState.Moving });
    }

    private void Forget()
    {
        if (Environment.TickCount64 - _heardAt <= Old)
            return;
        _before = null;
        Show(null);
    }

    private void Show(ScaleReading? now)
    {
        if (now == _weight)
            return;
        _weight = now;
        Changed?.Invoke();
    }

    public async ValueTask DisposeAsync()
    {
        await _turn.WaitAsync();
        _closed = true;
        await Display.ConnectAsync(null);
        if (_scanner.Lines is { } scanner)
            await scanner.DisposeAsync();
        if (_scale.Lines is { } scale)
            await scale.DisposeAsync();
        _turn.Release();
    }
}
