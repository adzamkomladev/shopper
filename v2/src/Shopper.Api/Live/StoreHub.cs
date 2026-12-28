using Microsoft.AspNetCore.SignalR;
using Npgsql;
using Shopper.Api.Registers;

namespace Shopper.Api.Live;

/// <summary>Where native tills listen. A register joins its own store's group; the server never takes calls here.</summary>
internal sealed class StoreHub(NpgsqlDataSource source) : Hub
{
    public const string Changed = "changed";

    public static string Group(Guid storeId) => $"store.{storeId}";

    public override async Task OnConnectedAsync()
    {
        var register = await RegisterAuth.ResolveAsync(Context.GetHttpContext()!, source, Context.ConnectionAborted);
        if (register is null)
        {
            Context.Abort();
            return;
        }
        await Groups.AddToGroupAsync(Context.ConnectionId, Group(register.StoreId), Context.ConnectionAborted);
        await base.OnConnectedAsync();
    }
}
