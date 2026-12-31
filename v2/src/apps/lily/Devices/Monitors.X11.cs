using System.Runtime.InteropServices;
using CushtyUI.Platform;

namespace Shopper.Desktop.Devices;

internal static partial class Monitors
{
    /// <summary>
    /// The monitor of an extended X11 desktop that the till is not on, or null when there is just one (including
    /// mirrored ones), when X cannot say, or when its libraries are missing. A second X screen is not a place a window
    /// can be dragged to, so a null here means no customer window rather than one over the cashier.
    /// </summary>
    private static CustomerPlace? OnX11(nuint till)
    {
        try
        {
            return OtherThan(till);
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
            return null;
        }
    }

    private static unsafe CustomerPlace? OtherThan(nuint till)
    {
        // Its own connection to the default display: the one the till drew with belongs to the toolkit.
        var display = XOpenDisplay(0);
        if (display == 0)
            return null;
        try
        {
            // XRRGetMonitors is RandR 1.5. A server without RandR or older than 1.5 can still draw, so ask first.
            if (XRRQueryVersion(display, out var major, out var minor) == 0 || (major, minor).CompareTo((1, 5)) < 0)
                return null;
            var root = XDefaultRootWindow(display);
            if (
                XGetGeometry(display, till, out _, out _, out _, out var width, out var height, out _, out _) == 0
                || XTranslateCoordinates(display, till, root, 0, 0, out var x, out var y, out _) == 0
            )
                return null;
            var found = XRRGetMonitors(display, root, 1, out var count);
            if (found is null)
                return null;
            var all = new ReadOnlySpan<MonitorInfo>(found, count).ToArray();
            XRRFreeMonitors(found);

            // Explicit monitors come before an automatic one, which can span several of them. Any monitor over ground
            // already taken is a clone or a span of it, and is not another place.
            var screens = new List<Rect>();
            foreach (var monitor in all.OrderBy(m => m.Automatic))
            {
                var at = new Rect(monitor.X, monitor.Y, monitor.Width, monitor.Height);
                if (at.Width > 0 && at.Height > 0 && !screens.Any(at.Overlaps))
                    screens.Add(at);
            }
            if (screens.Count < 2)
                return null;
            var own = screens.MaxBy(new Rect(x, y, (int)width, (int)height).Overlap);
            return screens.Where(s => s != own).Select(s => (Rect?)s).FirstOrDefault() is { } other
                ? new CustomerPlace(new WindowBounds(other.X, other.Y, other.Width, other.Height))
                : null;
        }
        finally
        {
            XCloseDisplay(display);
        }
    }

    private readonly record struct Rect(int X, int Y, int Width, int Height)
    {
        public bool Overlaps(Rect other) => Overlap(other) > 0;

        public long Overlap(Rect other) =>
            Math.Max(0L, Math.Min(X + Width, other.X + other.Width) - Math.Max(X, other.X))
            * Math.Max(0L, Math.Min(Y + Height, other.Y + other.Height) - Math.Max(Y, other.Y));
    }

    /// <summary>XRRMonitorInfo of RandR 1.5.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public nuint Name;
        public int Primary;
        public int Automatic;
        public int Outputs;
        public int X;
        public int Y;
        public int Width;
        public int Height;
        public int WidthInMillimetres;
        public int HeightInMillimetres;
        public nint OutputIds;
    }

    [LibraryImport("libX11.so.6")]
    private static partial nint XOpenDisplay(nint name);

    [LibraryImport("libX11.so.6")]
    private static partial nuint XDefaultRootWindow(nint display);

    [LibraryImport("libX11.so.6")]
    private static partial int XGetGeometry(
        nint display,
        nuint window,
        out nuint root,
        out int x,
        out int y,
        out uint width,
        out uint height,
        out uint border,
        out uint depth
    );

    [LibraryImport("libX11.so.6")]
    private static partial int XTranslateCoordinates(
        nint display,
        nuint from,
        nuint to,
        int x,
        int y,
        out int toX,
        out int toY,
        out nuint child
    );

    [LibraryImport("libX11.so.6")]
    private static partial int XCloseDisplay(nint display);

    [LibraryImport("libXrandr.so.2")]
    private static partial int XRRQueryVersion(nint display, out int major, out int minor);

    [LibraryImport("libXrandr.so.2")]
    private static unsafe partial MonitorInfo* XRRGetMonitors(nint display, nuint window, int active, out int count);

    [LibraryImport("libXrandr.so.2")]
    private static unsafe partial void XRRFreeMonitors(MonitorInfo* monitors);
}
