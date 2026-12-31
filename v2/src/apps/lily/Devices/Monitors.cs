using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using CushtyUI.Platform;

namespace Shopper.Desktop.Devices;

/// <summary>Where the customer's window goes.</summary>
/// <param name="Bounds">The whole of the other monitor, or null for a window that a person puts in its place.</param>
internal sealed record CustomerPlace(WindowBounds? Bounds);

internal static partial class Monitors
{
    private const uint Nearest = 2;

    /// <summary>
    /// The first monitor the till is not on, or null when there is only one.
    /// shortcut: apart from Windows and X11 monitors are not looked for (Wayland does not say where they are), and the window
    /// is an ordinary one to drag there.
    /// </summary>
    public static CustomerPlace? BesideTill(AppWindow till) =>
        OperatingSystem.IsWindows() ? Beside(till.Native.Window)
        : OperatingSystem.IsLinux() && till.Native.Kind is NativeSurfaceKind.Xlib or NativeSurfaceKind.Xcb
            ? OnX11((nuint)till.Native.Window)
        : new CustomerPlace(null);

    [SupportedOSPlatform("windows")]
    private static unsafe CustomerPlace? Beside(nint till)
    {
        var known = new List<(nint Monitor, Edges Edges)>();
        var list = GCHandle.Alloc(known);
        try
        {
            EnumDisplayMonitors(0, 0, &Note, GCHandle.ToIntPtr(list));
        }
        finally
        {
            list.Free();
        }
        var own = MonitorFromWindow(till, Nearest);
        foreach (var (monitor, at) in known)
            if (monitor != own)
                return new CustomerPlace(new WindowBounds(at.Left, at.Top, at.Right - at.Left, at.Bottom - at.Top));
        return null;
    }

    [UnmanagedCallersOnly]
    private static unsafe int Note(nint monitor, nint canvas, Edges* edges, nint list)
    {
        ((List<(nint, Edges)>)GCHandle.FromIntPtr(list).Target!).Add((monitor, *edges));
        return 1;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Edges
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool EnumDisplayMonitors(
        nint canvas,
        nint within,
        delegate* unmanaged<nint, nint, Edges*, nint, int> each,
        nint list
    );

    [LibraryImport("user32.dll")]
    private static partial nint MonitorFromWindow(nint window, uint otherwise);
}
