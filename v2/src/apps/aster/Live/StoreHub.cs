using Microsoft.AspNetCore.SignalR;
using Npgsql;
using Shopper.Application.Registers;
using Shopper.Apps.Aster.Registers;

namespace Shopper.Apps.Aster.Live;

/// <summary>Native tills listen here. Only the server chooses the store, from the device credential.</summary>
internal sealed class StoreHub(NpgsqlDataSource source, StoreListeners listeners) : Hub
{
    public const string Changed = "changed";

    public override async Task OnConnectedAsync()
    {
        var register = await RegisterAuth.ResolveAsync(Context.GetHttpContext()!, source, Context.ConnectionAborted);
        if (register is null)
        {
            Context.Abort();
            return;
        }
        Context.Items[typeof(RegisterScope)] = register;
        // The last authenticated connection wins. The durable feed covers hints missed during a reconnect.
        listeners.Join(register, Context.ConnectionId);
        await base.OnConnectedAsync();
    }

    public override Task OnDisconnectedAsync(Exception? exception)
    {
        if (Context.Items.TryGetValue(typeof(RegisterScope), out var value) && value is RegisterScope register)
            listeners.Leave(register, Context.ConnectionId);
        return base.OnDisconnectedAsync(exception);
    }
}

/// <summary>One box, one listener per register. A reconnect can arrive before the previous socket goes away.</summary>
internal sealed class StoreListeners
{
    private readonly Lock _gate = new();
    private readonly Dictionary<(Guid Org, Guid Store), Dictionary<Guid, string>> _stores = [];

    public void Join(RegisterScope register, string connection)
    {
        lock (_gate)
        {
            var key = (register.OrgId, register.StoreId);
            if (!_stores.TryGetValue(key, out var devices))
                _stores[key] = devices = [];
            devices[register.DeviceId] = connection;
        }
    }

    public void Leave(RegisterScope register, string connection)
    {
        lock (_gate)
        {
            var key = (register.OrgId, register.StoreId);
            if (!_stores.TryGetValue(key, out var devices) || devices.GetValueOrDefault(register.DeviceId) != connection)
                return;
            devices.Remove(register.DeviceId);
            if (devices.Count == 0)
                _stores.Remove(key);
        }
    }

    public string[] Connections(Guid org, Guid store)
    {
        lock (_gate)
            return _stores.TryGetValue((org, store), out var devices) ? [.. devices.Values] : [];
    }
}
