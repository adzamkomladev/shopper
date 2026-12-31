using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;
using Shopper.Contracts;

namespace Shopper.Sync;

/// <summary>
/// Hears that something changed, so the till need not ask every second. It only ever says "look now": a missed message
/// costs nothing, because the till also checks on its own.
/// </summary>
public sealed class LiveConnection : IAsyncDisposable
{
    private readonly HubConnection _hub;
    private readonly CancellationTokenSource _stop = new();
    private readonly Action _connected;
    private readonly Action _look;
    private Task _running = Task.CompletedTask;

    public LiveConnection(Uri server, ServerTrust trust, DeviceCredential device, Action look, Action connected)
    {
        _connected = connected;
        _look = look;
        _hub = new HubConnectionBuilder()
            .WithUrl(new Uri(server, "/hubs/store"), o =>
            {
                o.Headers["Authorization"] = $"Bearer {device.Token}";
                o.Headers[Protocol.DeviceHeader] = device.DeviceId.ToString();
                o.HttpMessageHandlerFactory = _ => trust.Handler();
                o.WebSocketConfiguration = socket =>
                    socket.RemoteCertificateValidationCallback = (_, certificate, sent, errors) =>
                        trust.Accepts(certificate, sent, errors);
            })
            .AddJsonProtocol(o => o.PayloadSerializerOptions.TypeInfoResolverChain.Insert(0, ContractsJson.Default))
            .WithAutomaticReconnect(new Forever())
            .Build();
        _hub.On<StoreSignal>("changed", _ => _look());
        // Losing it usually means the server went away, and the till should say so now rather than at its next check.
        _hub.Reconnecting += _ =>
        {
            _look();
            return Task.CompletedTask;
        };
        // The server may end a connection for good. A till wants the next one.
        _hub.Closed += _ =>
        {
            if (!_stop.IsCancellationRequested)
                _running = Task.Run(ConnectAsync);
            return Task.CompletedTask;
        };
        _hub.Reconnected += _ =>
        {
            connected();
            return Task.CompletedTask;
        };
    }

    public void Start() => _running = Task.Run(ConnectAsync);

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        await _running;
        await _hub.DisposeAsync();
        _stop.Dispose();
    }

    /// <summary>Automatic reconnect only starts after a first success, so that one is retried here.</summary>
    private async Task ConnectAsync()
    {
        for (var attempt = 0L; !_stop.IsCancellationRequested; attempt++)
        {
            try
            {
                await _hub.StartAsync(_stop.Token);
                _connected();
                return;
            }
            catch (Exception) when (!_stop.IsCancellationRequested)
            {
                // A failed initial handshake or a clean server close can bypass Reconnecting.
                // Ask sync to check the box once. Its own backoff controls offline retries.
                if (attempt == 0)
                    _look();
                await Task.Delay(Forever.After(attempt), _stop.Token).ContinueWith(_ => { }, TaskScheduler.Default);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private sealed class Forever : IRetryPolicy
    {
        public TimeSpan? NextRetryDelay(RetryContext context) => After(context.PreviousRetryCount);

        public static TimeSpan After(long attempt) =>
            TimeSpan.FromSeconds(Math.Min(30, 1 << (int)Math.Min(attempt, 5)) * (0.5 + Random.Shared.NextDouble() / 2));
    }
}
