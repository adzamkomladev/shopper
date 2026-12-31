using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Shopper.Tests.Support;
using static Shopper.Tests.Tills.CustomerScreenX11Native;
using Monitor = Shopper.Tests.Tills.CustomerScreenX11Native.Monitor;

namespace Shopper.Tests.Tills;

/// <summary>Places the native till on a primary XRandR monitor and observes its customer window on the second.</summary>
public sealed class CustomerScreenExtendedX11Tests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Customer_window_follows_the_available_X11_monitors(bool extended)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux() && File.Exists("/usr/bin/Xvfb"), "Needs Linux and Xvfb.");
        Assert.SkipUnless(NativeLibrary.TryLoad("libXrandr.so.2", out var randr), "Needs the XRandR library.");
        NativeLibrary.Free(randr);
        var executable = Path.GetFullPath(
            Path.Combine(
                AppContext.BaseDirectory,
                "../../../../../src/Shopper.Desktop/bin",
                new DirectoryInfo(AppContext.BaseDirectory).Parent!.Name,
                "net10.0/shopper-till"
            )
        );
        Assert.SkipUnless(File.Exists(executable), "Needs the built native till host.");
        await using var database = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        await using var till = await TestTill.EnrolAsync(box, database, shop);
        var manager = await till.ReadyAsync("Yaw Boateng", "1357");
        var settings = await till.Till.Settings.ReadAsync();
        await till.Till.Settings.SaveAsync(manager, settings.Value with { CustomerScreen = true }, settings.Revision);
        var folder = await till.LeaveAsync();
        var arguments = new List<string>
        {
            "-displayfd",
            "1",
            "-screen",
            "0",
            extended ? "2732x768x24" : "1366x768x24",
            "-nolisten",
            "tcp",
        };
        using var display = Process.Start(
            new ProcessStartInfo("/usr/bin/Xvfb", arguments) { RedirectStandardOutput = true, RedirectStandardError = true }
        )!;
        Process? native = null;
        nint x = 0;
        try
        {
            var number = await display.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(10));
            Assert.NotNull(number);
            var name = $":{number}";
            x = XOpenDisplay(name);
            Assert.NotEqual(0, x);
            var root = XDefaultRootWindow(x);
            if (extended)
                MakeMonitors(x, root);
            var start = new ProcessStartInfo(executable) { RedirectStandardOutput = true, RedirectStandardError = true };
            start.Environment["DISPLAY"] = name;
            start.Environment["SHOPPER_TILL_HOME"] = folder;
            start.Environment["DOTNET_PROCESSOR_COUNT"] = "2";
            var log = new ConcurrentQueue<string>();
            native = Process.Start(start)!;
            native.OutputDataReceived += (_, line) => log.Enqueue(line.Data ?? "");
            native.ErrorDataReceived += (_, line) => log.Enqueue(line.Data ?? "");
            native.BeginOutputReadLine();
            native.BeginErrorReadLine();
            await Until.TrueAsync(
                () => Task.FromResult(Windows(x, root).Count > 0),
                () => $"The till window did not appear: {string.Join('\n', log)}"
            );
            var cashier = Windows(x, root).First(w => w.Width == 1366);
            XMoveWindow(x, cashier.Id, 0, 0);
            XSync(x, false);
            if (extended)
                await Until.TrueAsync(
                    () => Task.FromResult(Windows(x, root).Count >= 2),
                    () => $"Customer window did not appear: {string.Join('\n', log)}"
                );
            await Task.Delay(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            Assert.False(native.HasExited, $"The till stopped unexpectedly: {string.Join('\n', log)}");
            if (!extended)
            {
                Assert.Single(Windows(x, root));
                return;
            }
            var customer = Assert.Single(Windows(x, root), w => w.Id != cashier.Id);
            Assert.True(
                customer.X >= 1366
                    && customer.X + customer.Width <= 2732
                    && customer.Y >= 0
                    && customer.Y + customer.Height <= 768,
                $"Customer window is at {customer.X},{customer.Y} {customer.Width}x{customer.Height}, not inside the second monitor."
            );
            XRRDeleteMonitor(x, root, XInternAtom(x, "customer", false));
            XSync(x, false);
            await Until.TrueAsync(
                () => Task.FromResult(Windows(x, root).Count == 1),
                () => "Customer window remained after the monitor was removed."
            );
        }
        finally
        {
            if (native is { HasExited: false })
            {
                native.Kill(entireProcessTree: true);
                await native.WaitForExitAsync();
            }
            native?.Dispose();
            if (x != 0)
                XCloseDisplay(x);
            if (!display.HasExited)
            {
                display.Kill(entireProcessTree: true);
                await display.WaitForExitAsync();
            }
        }
    }

    private static void MakeMonitors(nint display, nuint root)
    {
        var monitors = XRRGetMonitors(display, root, true, out var count);
        Assert.True(count > 0);
        var original = Marshal.PtrToStructure<Monitor>(monitors);
        Assert.True(original.OutputCount > 0);
        var cashier = new Monitor
        {
            Name = XInternAtom(display, "cashier", false),
            Primary = 1,
            OutputCount = 1,
            Width = 1366,
            Height = 768,
            MillimetresWidth = 350,
            MillimetresHeight = 200,
            Outputs = original.Outputs,
        };
        var customer = new Monitor
        {
            Name = XInternAtom(display, "customer", false),
            X = 1366,
            Width = 1366,
            Height = 768,
            MillimetresWidth = 350,
            MillimetresHeight = 200,
        };
        XRRSetMonitor(display, root, ref cashier);
        XRRSetMonitor(display, root, ref customer);
        XSync(display, false);
        XRRFreeMonitors(monitors);
        monitors = XRRGetMonitors(display, root, true, out count);
        XRRFreeMonitors(monitors);
        Assert.Equal(2, count);
    }

    private static List<(nuint Id, int X, int Y, int Width, int Height)> Windows(nint display, nuint root)
    {
        var result = new List<(nuint, int, int, int, int)>();
        if (XQueryTree(display, root, out _, out _, out var children, out var count) == 0)
            return result;
        try
        {
            foreach (var i in Enumerable.Range(0, (int)count))
            {
                var id = (nuint)Marshal.ReadIntPtr(children, i * IntPtr.Size);
                if (
                    XGetGeometry(display, id, out _, out var x, out var y, out var width, out var height, out _, out _) != 0
                    && width >= 300
                    && height >= 300
                )
                    result.Add((id, x, y, (int)width, (int)height));
            }
        }
        finally
        {
            XFree(children);
        }
        return result;
    }
}
