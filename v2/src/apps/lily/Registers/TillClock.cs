using System.Diagnostics;
using Shopper.Domain;

namespace Shopper.Desktop.Registers;

/// <summary>
/// The server's time as this till knows it: its own clock less the difference measured at the last handshake. If the
/// clock is set back between handshakes, the time since that handshake shows it. A jump forward is left alone: it looks
/// just like the computer having slept.
/// </summary>
public sealed class TillClock(Func<DateTimeOffset>? now = null)
{
    private static readonly TimeSpan Tolerance = TimeSpan.FromMinutes(1);
    private readonly Func<DateTimeOffset> _now = now ?? (() => DateTimeOffset.UtcNow);
    private readonly Lock _gate = new();
    private long _offsetMs;
    private (DateTimeOffset Server, long Ticks)? _anchor;

    public long OffsetMs
    {
        get
        {
            lock (_gate)
                return _offsetMs;
        }
    }

    /// <summary>The difference kept from an earlier run. It says nothing about the clock since.</summary>
    public void Restore(long offsetMs)
    {
        lock (_gate)
            _offsetMs = offsetMs;
    }

    public void Measured(long offsetMs)
    {
        lock (_gate)
        {
            _offsetMs = offsetMs;
            _anchor = (_now().AddMilliseconds(-offsetMs), Stopwatch.GetTimestamp());
        }
    }

    /// <summary>This till's own clock, and the same moment by the server's.</summary>
    public (DateTimeOffset Device, DateTimeOffset Server) Read()
    {
        lock (_gate)
        {
            var device = IsoTime.Truncate(_now());
            if (_anchor is { } anchor)
            {
                var expected = anchor.Server + Stopwatch.GetElapsedTime(anchor.Ticks);
                if (expected - device.AddMilliseconds(-_offsetMs) > Tolerance)
                    _offsetMs = (long)(device - expected).TotalMilliseconds;
            }
            return (device, device.AddMilliseconds(-_offsetMs));
        }
    }
}
