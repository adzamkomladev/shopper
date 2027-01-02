using System.Net;
using Shopper.Tests.Support;

namespace Shopper.Tests.Hosted;

public sealed class PublishedServicesTests
{
    [Fact]
    public async Task Published_services_boot_together_on_a_new_database_and_serve_their_own_routes()
    {
        var root = Environment.GetEnvironmentVariable("SHOPPER_HOSTED_PUBLISH");
        Assert.SkipUnless(root is not null, "Set SHOPPER_HOSTED_PUBLISH to the hosted publish directory.");
        await using var db = await Database.EmptyAsync();
        await using var worker = Box.CreateHost(db, "lotus");
        await worker.StartAsync(Path.Combine(root, "lotus", "lotus"));
        Assert.Equal("0", await db.OneAsync("SELECT count(*) FROM org"));

        await using var api = Box.CreateHost(db, "poppy");
        await using var live = Box.CreateHost(db, "violet");
        await using var portal = Box.CreateHost(db, "iris");
        await using var admin = Box.CreateHost(db, "dahlia");
        await using var store = Box.CreateHost(db, "aster");
        await api.StartAsync(Path.Combine(root, "poppy", "poppy"));
        await live.StartAsync(Path.Combine(root, "violet", "violet"));
        await portal.StartAsync(Path.Combine(root, "iris", "iris"));
        await admin.StartAsync(Path.Combine(root, "dahlia", "dahlia"));
        await store.StartAsync(Path.Combine(root, "aster", "aster"));

        await Until.TrueAsync(
            async () =>
            {
                using var ready = await store.Http.GetAsync("/health/ssr");
                return ready.IsSuccessStatusCode;
            },
            () => store.Log
        );
        Assert.Contains("Shop online with Shopper</h1>", await store.Http.GetStringAsync("/"));
        Assert.Contains("data-page", await portal.Http.GetStringAsync("/sign-in"));
        Assert.Contains("data-page", await admin.Http.GetStringAsync("/sign-in"));
        Assert.Equal(HttpStatusCode.NotFound, (await api.Http.GetAsync("/api/shop?slug=unknown")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await live.Http.PostAsync("/hubs/store/negotiate", null)).StatusCode);
        Assert.StartsWith("ok ", await worker.Http.GetStringAsync("/health"));
    }
}
