using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Shopper.Tests.Support;

public sealed record PrintedJob(byte[] Bytes)
{
    public string Text => Encoding.Latin1.GetString(Bytes);
    public int Kicks => Text.Split("\u001bp\0").Length - 1;
}

/// <summary>A receipt printer on the network: takes one job per connection, and closes the line when it has all of it.</summary>
public sealed class FakePrinter : IAsyncDisposable
{
    private readonly ConcurrentQueue<PrintedJob> _jobs = [];
    private readonly TcpListener _listener;
    private readonly Task _running;
    private readonly bool _keepsLineOpen;
    private readonly List<TcpClient> _open = [];

    public FakePrinter(int port = 0, bool keepsLineOpen = false)
    {
        _keepsLineOpen = keepsLineOpen;
        _listener = new TcpListener(IPAddress.Loopback, port);
        _listener.Start();
        _running = ServeAsync();
    }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    /// <summary>A port nothing listens on: a printer that is switched off.</summary>
    public static int DeadPort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    public IReadOnlyList<PrintedJob> Jobs => [.. _jobs];

    public async Task<PrintedJob> JobAsync(int number)
    {
        await Until.TrueAsync(() => Task.FromResult(_jobs.Count >= number), () => $"Job {number} did not reach the printer.");
        return _jobs.ElementAt(number - 1);
    }

    private async Task ServeAsync()
    {
        try
        {
            while (true)
            {
                var client = await _listener.AcceptTcpClientAsync();
                using var paper = new MemoryStream();
                await client.GetStream().CopyToAsync(paper);
                _jobs.Enqueue(new PrintedJob(paper.ToArray()));
                if (_keepsLineOpen)
                    _open.Add(client);
                else
                    client.Dispose();
            }
        }
        catch (Exception stopped) when (stopped is SocketException or ObjectDisposedException or OperationCanceledException)
        {
            // The test is over.
        }
    }

    public async ValueTask DisposeAsync()
    {
        _listener.Stop();
        await _running;
        _open.ForEach(c => c.Dispose());
    }
}
