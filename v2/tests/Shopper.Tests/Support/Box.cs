using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Reflection;
using Microsoft.AspNetCore.SignalR.Client;
using Shopper.Contracts;

namespace Shopper.Tests.Support;

/// <summary>
/// The box as a shop runs it: one process, over real HTTP. SHOPPER_BOX names a published binary to test instead of
/// this checkout's build.
/// </summary>
public sealed class Box : IAsyncDisposable
{
    public static readonly string? Published = Environment.GetEnvironmentVariable("SHOPPER_BOX");
    private readonly Database _database;
    private readonly ConcurrentQueue<string> _log = new();
    private Process _process = null!;

    private readonly Uri? _paystack;

    private Box(Database database, Uri? paystack) => (_database, _paystack) = (database, paystack);

    /// <summary>The revenue authority's SDC, from the next start on.</summary>
    public Uri? Sdc { get; set; }

    public Dictionary<string, string> Settings { get; } = [];

    public Uri Address { get; private set; } = null!;
    public HttpClient Http { get; private set; } = null!;
    public Process Process => _process;
    public string Log => string.Join('\n', _log.ToArray());

    public static async Task<Box> StartAsync(Database database, Uri? paystack = null)
    {
        var box = new Box(database, paystack);
        await box.StartAsync();
        return box;
    }

    public Task StartAsync() => StartAsync(Published);

    public async Task StartAsync(string? binary)
    {
        // The port stays the same across a restart, as a till expects.
        Address ??= new Uri($"http://127.0.0.1:{FreePort()}");
        _process = Run(_database, _paystack, Sdc, Settings, binary, "--urls", Address.ToString());
        _process.OutputDataReceived += (_, line) => _log.Enqueue(line.Data ?? "");
        _process.ErrorDataReceived += (_, line) => _log.Enqueue(line.Data ?? "");
        _process.BeginOutputReadLine();
        _process.BeginErrorReadLine();
        Http ??= new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { BaseAddress = Address };
        await Until.TrueAsync(
            async () =>
            {
                Assert.False(_process.HasExited, $"The box stopped:\n{Log}");
                return (await Http.GetAsync("/health")).IsSuccessStatusCode;
            },
            () => $"The box did not start:\n{Log}"
        );
    }

    public static async Task DemoAsync(Database database)
    {
        using var process = Run(database, null, null, [], null, "demo");
        var said = await process.StandardOutput.ReadToEndAsync();
        await process.WaitForExitAsync();
        Assert.True(process.ExitCode == 0, said + await process.StandardError.ReadToEndAsync());
    }

    /// <summary>Power loss: no shutdown code runs.</summary>
    public async Task KillAsync()
    {
        if (!await ControlContainerAsync("kill"))
            _process.Kill();
        await _process.WaitForExitAsync();
    }

    // A Compose deployment needs to kill and inspect the server inside the container, not the Docker client.
    public static async Task<bool> ControlContainerAsync(string command)
    {
        if (Environment.GetEnvironmentVariable("SHOPPER_COMPOSE_CONTROL") is not { } controller)
            return false;
        using var operation = Process.Start(controller, command)!;
        await operation.WaitForExitAsync();
        Assert.Equal(0, operation.ExitCode);
        return true;
    }

    /// <summary>Listens the way a till does, and remembers what it heard.</summary>
    public async Task<(HubConnection Hub, List<StoreSignal> Heard)> ListenAsync(DemoRegister register)
    {
        var heard = new List<StoreSignal>();
        var hub = new HubConnectionBuilder()
            .WithUrl(new Uri(Address, "/hubs/store"), o => register.Authorize(o.Headers))
            .WithAutomaticReconnect()
            .Build();
        hub.On<StoreSignal>("changed", heard.Add);
        await hub.StartAsync();
        return (hub, heard);
    }

    public async Task<HttpResponseMessage> SendAsync(
        HttpMethod method,
        string path,
        object? body,
        DemoRegister? register,
        string? proof = null
    )
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
            request.Content = JsonContent.Create(body, body.GetType(), options: ContractsJson.Default.Options);
        var headers = new Dictionary<string, string>();
        register?.Authorize(headers);
        if (proof is not null)
            headers[Protocol.SessionHeader] = proof;
        foreach (var (name, value) in headers)
            request.Headers.Add(name, value);
        return await Http.SendAsync(request);
    }

    public async ValueTask DisposeAsync()
    {
        if (!_process.HasExited)
            await KillAsync();
        _process.Dispose();
        Http.Dispose();
    }

    private static Process Run(
        Database database,
        Uri? paystack,
        Uri? sdc,
        Dictionary<string, string> settings,
        string? binary,
        params string[] arguments
    )
    {
        var configuration = typeof(Box).Assembly.GetCustomAttribute<AssemblyConfigurationAttribute>()!.Configuration;
        var built = Path.GetFullPath(
            Path.Combine(AppContext.BaseDirectory, $"../../../../../src/Shopper.Api/bin/{configuration}/net10.0/shopper")
        );
        var start = new ProcessStartInfo(binary ?? Published ?? built, arguments)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = Path.GetTempPath(),
        };
        start.Environment["SHOPPER_DATABASE"] = database.ConnectionString;
        start.Environment["ASPNETCORE_ENVIRONMENT"] = "Production";
        if (paystack is not null)
        {
            start.Environment["SHOPPER_PAYSTACK_KEY"] = FakePaystack.Key;
            start.Environment["SHOPPER_PAYSTACK_WEBHOOK_SECRET"] = FakePaystack.Secret;
            start.Environment["SHOPPER_PAYSTACK_ADDRESS"] = paystack.ToString();
        }
        if (sdc is not null)
        {
            start.Environment["SHOPPER_SDC_URL"] = sdc.ToString();
            start.Environment["SHOPPER_SDC_KEY"] = FakeSdc.Key;
        }
        foreach (var setting in settings)
            start.Environment[setting.Key] = setting.Value;
        return Process.Start(start)!;
    }

    internal static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
}

public static class Until
{
    /// <summary>Waits for something another process does. A connection refused on the way counts as "not yet".</summary>
    public static async Task TrueAsync(Func<Task<bool>> reached, Func<string>? why = null, int seconds = 20)
    {
        var watch = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                if (await reached())
                    return;
            }
            catch (HttpRequestException) { }
            if (watch.Elapsed.TotalSeconds > seconds)
                Assert.Fail(why?.Invoke() ?? $"Nothing happened within {seconds} seconds.");
            await Task.Delay(50);
        }
    }
}
