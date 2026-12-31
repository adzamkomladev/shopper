using System.Net;
using Shopper.Tests.Support;

namespace Shopper.Tests.Hosted;

public sealed class HubTests
{
    [Fact]
    public async Task Only_enrolled_tills_can_negotiate_and_no_api_is_served()
    {
        await using var db = await Database.EmptyAsync();
        await using var live = await Box.StartHostAsync(db, "violet");
        Assert.Equal(HttpStatusCode.Unauthorized, (await live.Http.PostAsync("/hubs/store/negotiate", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await live.Http.GetAsync("/api/shop")).StatusCode);
    }

    [Fact]
    public async Task A_removed_staff_member_cannot_reconnect_with_an_old_cookie()
    {
        await using var db = await Database.EmptyAsync();
        await DemoRegister.CreateAsync(db);
        await using var iris = await Box.StartHostAsync(db, "iris");
        await using var live = await Box.StartHostAsync(db, "violet");
        using var staff = new Browser(iris.Address);
        await staff.PostAsync(
            "/sign-in",
            new
            {
                shopCode = "makola",
                email = "ama@makola.test",
                password = "makola-owner",
            }
        );
        var hub = new Uri(live.Address, "/inertia-live").AbsoluteUri;
        Assert.Equal(HttpStatusCode.BadRequest, await staff.StatusAsync(hub));
        await db.RunAsync(
            "UPDATE member SET deactivated_at=now() WHERE user_id IN (SELECT id FROM \"user\" WHERE email='ama@makola.test')"
        );
        Assert.Equal(HttpStatusCode.Unauthorized, await staff.StatusAsync(hub));
    }
}
