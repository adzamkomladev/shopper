using System.Net;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

public sealed class IsolationTests
{
    [Fact]
    public async Task Hosted_origins_expose_only_their_own_pages()
    {
        await using var database = await Database.EmptyAsync();
        await OnlineShop.OpenAsync(database);
        await using var aster = await Box.StartHostAsync(database, "aster");
        await using var iris = await Box.StartHostAsync(database, "iris");
        await using var dahlia = await Box.StartHostAsync(database, "dahlia");

        foreach (var host in new[] { aster, iris, dahlia })
            Assert.Equal(HttpStatusCode.NotFound, (await host.Http.GetAsync("/api/shop")).StatusCode);

        Assert.Contains("landing", await aster.Http.GetStringAsync("/"));
        Assert.Contains("Makola Fresh Market", await aster.Http.GetStringAsync("/shop/makola"));
        Assert.Equal(HttpStatusCode.NotFound, (await aster.Http.GetAsync("/sign-in")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await aster.Http.GetAsync("/platform")).StatusCode);

        Assert.Contains("sign-in", await iris.Http.GetStringAsync("/sign-in"));
        Assert.Equal(HttpStatusCode.Found, (await iris.Http.GetAsync("/manage")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await iris.Http.GetAsync("/platform")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await iris.Http.GetAsync("/shop/makola")).StatusCode);

        Assert.Contains("sign-in", await dahlia.Http.GetStringAsync("/sign-in"));
        Assert.Equal(HttpStatusCode.Found, (await dahlia.Http.GetAsync("/platform")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await dahlia.Http.GetAsync("/manage")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await dahlia.Http.GetAsync("/signup")).StatusCode);
    }
}
