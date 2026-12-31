using System.Reflection;
using Shopper.Desktop.Customers;
using Shopper.Desktop.Devices;
using Shopper.Desktop.Printing;
using Shopper.Desktop.Registers;
using Shopper.Desktop.Returns;
using Shopper.Desktop.Selling;
using Shopper.Desktop.Stock;
using Shopper.Desktop.Storage;
using Shopper.Desktop.Sync;
using Shopper.Sync;

namespace Shopper.Desktop;

/// <summary>An enrolled till with its data open: what the screens work with.</summary>
public sealed class Till : IAsyncDisposable
{
    /// <summary>The project's version, stamped by the build.</summary>
    public static readonly string Version = typeof(Till)
        .Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!
        .InformationalVersion.Split('+')[0];

    private readonly LiveConnection _live;
    private readonly TillSync _sync;

    private Till(RegisterHome home, RegisterFile register, RegisterSecrets secrets, LocalStore store, TillClock clock)
    {
        Register = register;
        Store = store;
        var trust = new ServerTrust(register.ServerCertificate);
        var device = new DeviceCredential(register.DeviceId, secrets.DeviceToken);
        Client = new ShopClient(register.Server, trust, device)
        {
            SessionOf = proof => store.ReadAsync(db => HostSessions.Upload(db, proof)),
        };
        var commands = new LocalCommands(store, register.OrgId, register.DeviceId, register.BranchId, Version);
        var catalogue = new LocalCatalogue(register.OrgId, register.BranchId);
        Stock = new StockDesk(register, store, commands, clock);
        Approvals = new Approvals(register, store, commands, clock);
        Shifts = new Shifts(register, store, commands, Approvals, clock, Version);
        Counter = new Counter(register, Client, store, commands, catalogue, Shifts, Approvals, clock, Version);
        Customers = new LocalCustomers(register, store, commands, clock);
        Accounts = new AccountDesk(register, commands, Shifts, Client, clock);
        SignIn = new CashierSignIn(register, Client, store, commands, clock);
        Returns = new ReturnDesk(register, Client, store, commands, catalogue, Shifts, Approvals, clock, Version);
        Settings = new SettingsDesk(register, store, commands, clock);
        Printing = new PrintDesk(register, store, commands, Shifts, clock);
        _sync = new TillSync(
            new Exchange(register, Client, store, commands, catalogue, Approvals, clock, Version, new Relocation(home, register))
        );
        _live = new LiveConnection(register.Server, trust, device, _sync.Nudge, _sync.Reconnected);
    }

    public RegisterFile Register { get; }
    public LocalStore Store { get; }
    public ShopClient Client { get; }
    public StockDesk Stock { get; }
    public Shifts Shifts { get; }
    public Counter Counter { get; }
    public LocalCustomers Customers { get; }
    public AccountDesk Accounts { get; }
    public ReturnDesk Returns { get; }
    public Approvals Approvals { get; }
    public SettingsDesk Settings { get; }
    public PrintDesk Printing { get; }
    public DeviceDesk Devices { get; } = new();
    public CashierSignIn SignIn { get; }
    public SyncStatus Status => _sync.Status;

    /// <summary>Raised on a background thread when <see cref="Status"/> changes or new prices arrive.</summary>
    public event Action? Changed
    {
        add => _sync.Changed += value;
        remove => _sync.Changed -= value;
    }

    public static async Task<Till> OpenAsync(RegisterHome home, RegisterFile register, Func<DateTimeOffset>? now = null)
    {
        var secrets = Sealing.Open(register.Secrets);
        var store = await Task.Run(() => LocalStore.Open(home.Database, secrets.DatabaseKey));
        var clock = new TillClock(now);
        clock.Restore(
            await store.ReadAsync(db =>
                db.First($"SELECT clock_offset_ms FROM till_state WHERE device_id = {register.DeviceId}", r => r.GetInt64(0))
            )
        );
        var till = new Till(home, register, secrets, store, clock);
        await till.Devices.ApplyAsync((await till.Settings.ReadAsync()).Value);
        return till;
    }

    /// <summary>Starts keeping in step with the server.</summary>
    public void Connect()
    {
        _sync.Start();
        _live.Start();
    }

    /// <summary>One pass with the server, for a caller that wants to wait for it.</summary>
    public Task SyncOnceAsync(CancellationToken ct = default) => _sync.OnceAsync(ct);

    /// <summary>A sale was made or a price changed here: do not wait for the next minute.</summary>
    public void Nudge() => _sync.Nudge();

    public async ValueTask DisposeAsync()
    {
        await Devices.DisposeAsync();
        await _live.DisposeAsync();
        await _sync.DisposeAsync();
        await Printing.DisposeAsync();
        Client.Dispose();
        Store.Dispose();
    }
}
