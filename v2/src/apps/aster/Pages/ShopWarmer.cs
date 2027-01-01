namespace Shopper.Apps.Aster.Pages;

/// <summary>Swap the counters so ranking and rendering never hold up incoming visits.</summary>
internal sealed class ShopTraffic
{
    private readonly Lock _gate = new();
    private Dictionary<string, int> _visits = [];

    public int PopularCount { get; set; }

    public void Visit(string slug)
    {
        lock (_gate)
            _visits[slug] = _visits.GetValueOrDefault(slug) + 1;
    }

    public Dictionary<string, int> Collect()
    {
        lock (_gate)
        {
            var visits = _visits;
            _visits = [];
            return visits;
        }
    }
}

internal sealed class ShopWarmer(ShopTraffic traffic, IInertiaSsrPrewarmer prewarmer, TimeProvider clock) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1), clock);
        var history = new Queue<(DateTimeOffset At, Dictionary<string, int> Visits)>();
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            var now = clock.GetUtcNow();
            var visits = traffic.Collect();
            if (visits.Count > 0)
                history.Enqueue((now, visits));
            while (history.TryPeek(out var oldest) && oldest.At <= now.AddMinutes(-15))
                history.Dequeue();

            var popular = history
                .SelectMany(bucket => bucket.Visits)
                .AggregateBy(visit => visit.Key, 0, (total, visit) => total + visit.Value)
                .OrderByDescending(shop => shop.Value)
                .ThenBy(shop => shop.Key, StringComparer.Ordinal)
                .Take(50)
                .Select(shop => shop.Key)
                .ToArray();

            // WarmAsync can run two paths concurrently. Give the single QuickJS worker one at a time.
            foreach (var slug in popular)
                await prewarmer.WarmAsync([$"{ShopVisit.Root}/{Uri.EscapeDataString(slug)}"], stoppingToken);
            traffic.PopularCount = popular.Length;
        }
    }
}
