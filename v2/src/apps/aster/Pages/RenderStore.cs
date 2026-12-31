using ZiggyCreatures.Caching.Fusion;

namespace Shopper.Apps.Aster.Pages;

internal sealed class RenderStore(IFusionCache cache) : IInertiaCacheStore
{
    public ValueTask<byte[]?> GetAsync(InertiaCacheKey key, CancellationToken cancellationToken) =>
        cache.GetOrDefaultAsync<byte[]?>(key.ToString(), token: cancellationToken);

    public ValueTask SetAsync(
        InertiaCacheKey key,
        byte[] value,
        InertiaCacheEntryOptions options,
        CancellationToken cancellationToken
    ) =>
        cache.SetAsync(
            key.ToString(),
            value,
            new FusionCacheEntryOptions { Duration = options.Expiration, Size = value.Length },
            options.Tags,
            cancellationToken
        );

    public ValueTask RemoveAsync(InertiaCacheKey key, CancellationToken cancellationToken) =>
        cache.RemoveAsync(key.ToString(), token: cancellationToken);

    public ValueTask RemoveByTagAsync(string tag, CancellationToken cancellationToken) =>
        cache.RemoveByTagAsync(tag, token: cancellationToken);
}
