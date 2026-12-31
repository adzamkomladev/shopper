using System.Runtime.InteropServices;

namespace Shopper.Tests.Tills;

internal static class CustomerScreenX11Native
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct Monitor
    {
        public nuint Name;
        public int Primary,
            Automatic,
            OutputCount,
            X,
            Y,
            Width,
            Height,
            MillimetresWidth,
            MillimetresHeight;
        public nint Outputs;
    }
#pragma warning disable SYSLIB1054, IDE1006, CA2101 // Xlib and RandR are used only by this Linux integration test.
    [DllImport("libX11.so.6")]
    internal static extern nint XOpenDisplay(string display);

    [DllImport("libX11.so.6")]
    internal static extern nuint XDefaultRootWindow(nint display);

    [DllImport("libX11.so.6")]
    internal static extern nuint XInternAtom(nint display, string name, bool onlyIfExists);

    [DllImport("libX11.so.6")]
    internal static extern int XQueryTree(
        nint display,
        nuint window,
        out nuint root,
        out nuint parent,
        out nint children,
        out uint count
    );

    [DllImport("libX11.so.6")]
    internal static extern int XGetGeometry(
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

    [DllImport("libX11.so.6")]
    internal static extern int XMoveWindow(nint display, nuint window, int x, int y);

    [DllImport("libX11.so.6")]
    internal static extern int XSync(nint display, bool discard);

    [DllImport("libX11.so.6")]
    internal static extern int XFree(nint data);

    [DllImport("libX11.so.6")]
    internal static extern int XCloseDisplay(nint display);

    [DllImport("libXrandr.so.2")]
    internal static extern nint XRRGetMonitors(nint display, nuint window, bool active, out int count);

    [DllImport("libXrandr.so.2")]
    internal static extern void XRRSetMonitor(nint display, nuint window, ref Monitor monitor);

    [DllImport("libXrandr.so.2")]
    internal static extern void XRRDeleteMonitor(nint display, nuint window, nuint name);

    [DllImport("libXrandr.so.2")]
    internal static extern void XRRFreeMonitors(nint monitors);
#pragma warning restore SYSLIB1054, IDE1006, CA2101
}
