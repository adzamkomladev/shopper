using Shopper.Sync;

namespace Shopper.Desktop.Sync;

public enum ServerState
{
    Connecting,
    Online,
    Offline,

    /// <summary>The server no longer knows this till. It can still sell; its sales wait.</summary>
    Refused,

    /// <summary>The till and the server speak different versions.</summary>
    Outdated,
}

/// <param name="Cursor">How far this till has read the shop's changes. Null until it has a catalogue to sell from.</param>
/// <param name="News">Moves on when something the other values do not show has changed, such as a MoMo payment.</param>
public sealed record SyncStatus(ServerState Server, int Pending, int Blocked, string? Cursor, string? Problem, int News = 0)
{
    public bool Ready => Cursor is not null;
}

/// <summary>
/// Keeps the till and the shop's server in step, in the background: sales go up, prices come down. Selling never waits
/// for it. It runs again when something is sold, when the server says something changed, and once a minute regardless.
/// </summary>
internal sealed class TillSync(Exchange exchange) : IAsyncDisposable
{
    private static readonly TimeSpan Idle = TimeSpan.FromMinutes(1);
    private readonly CancellationTokenSource _stop = new();
    private readonly SemaphoreSlim _nudge = new(0);
    private Task _running = Task.CompletedTask;

    public SyncStatus Status { get; private set; } = new(ServerState.Connecting, 0, 0, null, null);

    /// <summary>Raised on a background thread.</summary>
    public event Action? Changed;

    public void Start() => _running = Task.Run(LoopAsync);

    /// <summary>Something was sold, or the server said to look.</summary>
    public void Nudge()
    {
        // A price save can finish as the window closes. The next sync sees it on reopening.
        lock (_nudge)
        {
            if (!_stop.IsCancellationRequested)
                _nudge.Release();
        }
    }

    /// <summary>The live connection came back, perhaps to a replaced or restored server: introduce the till again.</summary>
    public void Reconnected()
    {
        exchange.Forget();
        Nudge();
    }

    public async Task OnceAsync(CancellationToken ct)
    {
        try
        {
            await exchange.RunAsync(() => SayAsync(ServerState.Online, null), ct);
        }
        catch (ServerRefused)
        {
            exchange.Forget();
            throw;
        }
        await SayAsync(ServerState.Online, null);
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        await _running;
        lock (_nudge)
        {
            _nudge.Dispose();
            _stop.Dispose();
        }
    }

    private async Task LoopAsync()
    {
        await SayAsync(ServerState.Connecting, null);
        for (var failures = 0; !_stop.IsCancellationRequested; )
        {
            var wait = Idle;
            try
            {
                await OnceAsync(_stop.Token);
                failures = 0;
            }
            catch (ServerUnreachable away)
            {
                exchange.Forget();
                wait = TimeSpan.FromSeconds(Math.Min(60, 1 << Math.Min(failures++, 6)) * (0.5 + Random.Shared.NextDouble() / 2));
                await SayAsync(ServerState.Offline, away.Message);
            }
            catch (ServerRefused no)
            {
                await SayAsync(no.Status == 409 ? ServerState.Outdated : ServerState.Refused, no.Message);
            }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested)
            {
                return;
            }
            catch (Exception failed)
            {
                // Selling goes on whatever happens here, so a surprise is shown and tried again rather than ending the loop.
                await SayAsync(ServerState.Offline, failed.Message);
            }
            await PauseAsync(wait);
        }
    }

    private async Task PauseAsync(TimeSpan wait)
    {
        try
        {
            await _nudge.WaitAsync(wait, _stop.Token);
            while (_nudge.Wait(0)) { }
        }
        catch (OperationCanceledException) { }
    }

    private async Task SayAsync(ServerState server, string? problem)
    {
        var (pending, blocked, cursor) = await exchange.StandingAsync();
        var next = new SyncStatus(server, pending, blocked, cursor, problem, exchange.News);
        if (next == Status)
            return;
        Status = next;
        Changed?.Invoke();
    }
}
