using Runwick;
using Shopper.Persistence.Commands;

namespace Shopper.Jobs;

/// <summary>Tells every open screen of a store that something it shows has moved. Staged with the change itself.</summary>
[JobName("store.changed")]
public sealed record StoreChangedJob(Guid OrgId, Guid StoreId, string Topic, long Head) : IQueueJob;

/// <summary>Where live messages leave from: the host's hubs.</summary>
public interface ILivePublisher
{
    Task PublishAsync(StoreChanged change, CancellationToken ct);
}

/// <summary>Running twice is harmless: the message carries no data, only "read again up to this number".</summary>
internal sealed class StoreChangedHandler(ILivePublisher live) : IJobHandler<StoreChangedJob>
{
    public Task HandleAsync(StoreChangedJob job, CancellationToken cancellationToken) =>
        live.PublishAsync(new StoreChanged(job.OrgId, job.StoreId, job.Topic, job.Head), cancellationToken);
}
