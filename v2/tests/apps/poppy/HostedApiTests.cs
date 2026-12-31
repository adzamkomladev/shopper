using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Shopper.Contracts;
using Shopper.Tests.Support;

namespace Shopper.Tests.Hosted;

public sealed class HostedApiTests
{
    [Fact]
    public async Task Hosted_api_exposes_no_browser_or_socket_endpoints()
    {
        await using var db = await Database.EmptyAsync();
        await DemoRegister.CreateAsync(db);
        await using var api = await Box.StartHostAsync(db, "poppy");
        Assert.Equal(HttpStatusCode.NotFound, (await api.Http.GetAsync("/sign-in")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await api.Http.PostAsync("/hubs/store/negotiate", null)).StatusCode);
    }

    [Fact]
    public async Task Enrollment_lookup_requires_the_shop_code_and_keeps_the_legacy_contract()
    {
        await using var db = await Database.EmptyAsync();
        var (_, register) = await DemoRegister.CreateAsync(db);
        const string other = "00000000-0000-7000-8000-000000000001";
        await db.RunAsync($"INSERT INTO org(id,name,slug) VALUES ('{other}','Other Shop','elsewhere')");
        await using var api = await Box.StartHostAsync(db, "poppy");

        using var implicitShop = await api.Http.GetAsync("/api/shop");
        Assert.Equal(HttpStatusCode.BadRequest, implicitShop.StatusCode);
        var refusal = await implicitShop.Content.ReadFromJsonAsync(ContractsJson.Default.ErrorResponse);
        Assert.Equal("MALFORMED", refusal?.Code);
        Assert.Equal(HttpStatusCode.NotFound, (await api.Http.GetAsync("/api/shop?slug=unknown")).StatusCode);
        var shop = await api.Http.GetFromJsonAsync("/api/shop?slug=MAKOLA", ContractsJson.Default.ShopResponse);
        Assert.Equal(register.Scope.OrgId, shop?.OrgId);
        Assert.Equal(Protocol.Version, shop?.Protocol);

        Assert.Equal(HttpStatusCode.NotFound, (await api.Http.GetAsync("/orgs/current")).StatusCode);
        Assert.Equal("null", await api.Http.GetStringAsync("/orgs/current?optional=1"));
        var legacy = JsonNode.Parse(await api.Http.GetStringAsync("/orgs/makola"))!.AsObject();
        Assert.Equal(["id", "name"], legacy.Select(item => item.Key).Order());
        Assert.Equal(register.Scope.OrgId.ToString(), (string?)legacy["id"]);
    }
}
