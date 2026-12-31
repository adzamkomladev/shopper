using System.Net;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

public sealed class RouteBoundaryTests
{
    [Fact]
    public async Task The_box_serves_tills_and_local_staff_on_its_own_origin()
    {
        await using var database = await Database.EmptyAsync();
        await OnlineShop.OpenAsync(database);
        await using var box = await Box.StartAsync(database);

        Assert.Contains("Makola Fresh Market", await box.Http.GetStringAsync("/api/shop"));
        Assert.Contains("data-page", await box.Http.GetStringAsync("/sign-in"));
        Assert.Equal(HttpStatusCode.NotFound, (await box.Http.GetAsync("/shop/makola")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await box.Http.GetAsync("/platform")).StatusCode);
    }
}
