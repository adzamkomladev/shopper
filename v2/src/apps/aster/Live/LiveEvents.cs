using System.Security.Claims;
using Microsoft.AspNetCore.SignalR;
using Shopper.Contracts;
using Shopper.Jobs;
using Shopper.Persistence.Commands;

namespace Shopper.Apps.Aster.Live;

/// <summary>What open pages listen to. A person hears only their own shop.</summary>
internal static class LiveEvents
{
    public const string OrgClaim = "org";

    public static string? Shop(ClaimsPrincipal? user) => user?.FindFirst(OrgClaim)?.Value is { } id ? $"shop.{id}" : null;

    public static LiveEvent Of(Guid orgId, string topic) => new(topic, LiveChannel.Private($"shop.{orgId}"));
}

/// <summary>Sends one committed change to the pages and to the tills. It says what moved; each reader fetches its own data.</summary>
internal sealed class LivePublisher(IInertiaLive pages, IHubContext<StoreHub> tills, StoreListeners listeners) : ILivePublisher
{
    public async Task PublishAsync(StoreChanged change, CancellationToken ct)
    {
        await pages.PublishAsync(LiveEvents.Of(change.OrgId, change.Topic), cancellationToken: ct);
        await tills
            .Clients.Clients(listeners.Connections(change.OrgId, change.StoreId))
            .SendAsync(StoreHub.Changed, new StoreSignal(change.StoreId, change.Topic, change.Head), ct);
    }
}
