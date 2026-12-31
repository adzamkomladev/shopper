using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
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
    private readonly string _flower;

    private Box(Database database, string flower, Uri? paystack) =>
        (_database, _flower, _paystack) = (database, flower, paystack);

    /// <summary>The revenue authority's SDC, from the next start on.</summary>
    public Uri? Sdc { get; set; }

    public Dictionary<string, string> Settings { get; } = [];

    public Uri Address { get; } = new($"http://127.0.0.1:{FreePort()}");
    public HttpClient Http { get; private set; } = null!;
    public Process Process => _process;
    public string Log => string.Join('\n', _log.ToArray());

    public static async Task<Box> StartAsync(Database database, Uri? paystack = null)
    {
        var box = CreateHost(database, "rose", paystack);
        await box.StartAsync();
        return box;
    }

    public static Box CreateHost(Database database, string flower, Uri? paystack = null) => new(database, flower, paystack);

    public static async Task<Box> StartHostAsync(Database database, string flower, Dictionary<string, string>? settings = null)
    {
        var host = CreateHost(database, flower);
        if (settings is not null)
            foreach (var setting in settings)
                host.Settings.Add(setting.Key, setting.Value);
        await host.StartAsync();
        return host;
    }

    public async Task<Box> StartSiblingAsync(string flower)
    {
        var host = CreateHost(_database, flower, _paystack);
        host.CopySettingsFrom(this);
        await host.StartAsync();
        return host;
    }

    public void CopySettingsFrom(Box source)
    {
        foreach (var setting in source.Settings)
            Settings[setting.Key] = setting.Value;
    }

    public Task StartAsync() => StartAsync(null);

    public async Task StartAsync(string? binary)
    {
        // The port stays the same across a restart, as a till expects.
        _process?.Dispose();
        _process = null!;
        _process = HostProcess.Start(
            _database,
            _paystack,
            Sdc,
            Settings,
            binary ?? Binary(_flower),
            "--urls",
            Address.ToString()
        );
        _process.OutputDataReceived += (_, line) => _log.Enqueue(line.Data ?? "");
        _process.ErrorDataReceived += (_, line) => _log.Enqueue(line.Data ?? "");
        _process.BeginOutputReadLine();
        _process.BeginErrorReadLine();
        Http ??= new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { BaseAddress = Address };
        try
        {
            await Until.TrueAsync(
                async () =>
                {
                    Assert.False(_process.HasExited, $"{_flower} stopped:\n{Log}");
                    using var response = await Http.GetAsync("/health");
                    return response.IsSuccessStatusCode;
                },
                () => $"{_flower} did not start:\n{Log}"
            );
        }
        catch
        {
            await DisposeAsync();
            throw;
        }
    }

    public static async Task DemoAsync(Database database)
    {
        using var process = HostProcess.Start(database, null, null, [], Binary("rose"), "demo");
        var said = await process.StandardOutput.ReadToEndAsync();
        await process.WaitForExitAsync();
        Assert.True(process.ExitCode == 0, said + await process.StandardError.ReadToEndAsync());
    }

    /// <summary>Power loss: no shutdown code runs.</summary>
    public async Task KillAsync()
    {
        if (_flower != "rose" || !await ControlContainerAsync("kill"))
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
        if (_process is not null)
        {
            if (!_process.HasExited)
                await KillAsync();
            _process.Dispose();
            _process = null!;
        }
        Http?.Dispose();
    }

    private static string Binary(string flower) =>
        flower == "rose" ? Published ?? CheckoutPaths.Rose : CheckoutPaths.Host(flower, flower);

    internal static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
}
