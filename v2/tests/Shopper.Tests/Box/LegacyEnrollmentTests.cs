using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Shopper.Application.Registers;
using Shopper.Contracts;
using Shopper.Persistence.Commands;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

public sealed class LegacyEnrollmentTests
{
    [Fact]
    public async Task A_box_lookup_cannot_be_switched_to_another_tenant_by_slug_or_header()
    {
        await using var db = await Database.EmptyAsync();
        var (_, register) = await DemoRegister.CreateAsync(db);
        const string other = "ffffffff-ffff-7fff-bfff-ffffffffffff";
        await db.RunAsync($"INSERT INTO org(id,name,slug) VALUES ('{other}','Other Shop','elsewhere')");
        await using var box = await Box.StartAsync(db);
        using var request = new HttpRequestMessage(HttpMethod.Get, "/orgs/elsewhere");
        request.Headers.Add("X-Shopper-Org", other);
        Assert.Equal(HttpStatusCode.NotFound, (await box.Http.SendAsync(request)).StatusCode);
        var own = await box.Http.GetAsync("/orgs/makola");
        Assert.Equal(HttpStatusCode.OK, own.StatusCode);
        Assert.Equal(register.Scope.OrgId.ToString(), (string?)JsonNode.Parse(await own.Content.ReadAsStringAsync())!["id"]);
    }

    [Fact]
    public async Task Hosted_current_has_no_shop_unless_optional_and_direct_slug_still_resolves()
    {
        await using var db = await Database.EmptyAsync();
        var (_, register) = await DemoRegister.CreateAsync(db);
        await using var box = await Box.StartAsync(db);
        var local = await box.Http.GetAsync("/orgs/current");
        Assert.Equal(HttpStatusCode.OK, local.StatusCode);
        Assert.Equal(register.Scope.OrgId.ToString(), (string?)JsonNode.Parse(await local.Content.ReadAsStringAsync())!["id"]);
        await box.KillAsync();
        box.Settings["SHOPPER_PUBLIC_ORIGIN"] = box.Address.ToString();
        await box.StartAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await box.Http.GetAsync("/orgs/current")).StatusCode);
        var optional = await box.Http.GetAsync("/orgs/current?optional=1");
        Assert.Equal(HttpStatusCode.OK, optional.StatusCode);
        Assert.Null(JsonNode.Parse(await optional.Content.ReadAsStringAsync()));
        Assert.Equal(HttpStatusCode.OK, (await box.Http.GetAsync("/orgs/makola")).StatusCode);
    }

    [Fact]
    public async Task Legacy_shop_lookup_exposes_only_id_and_name_then_the_code_enrols_once()
    {
        await using var db = await Database.EmptyAsync();
        var (shop, register) = await DemoRegister.CreateAsync(db);
        var code = await new Enrollment(shop.Commands).IssueAsync(
            new CommandContext(register.Scope.OrgId, "test"),
            register.Scope.BranchId,
            default
        );
        await using var box = await Box.StartAsync(db);
        var lookup = await box.Http.GetAsync("/orgs/%20%20MAKOLA%20%20");
        Assert.Equal(HttpStatusCode.OK, lookup.StatusCode);
        var data = JsonNode.Parse(await lookup.Content.ReadAsStringAsync())!.AsObject();
        Assert.Equal(["id", "name"], data.Select(item => item.Key).Order());
        Assert.Equal(register.Scope.OrgId.ToString(), (string?)data["id"]);
        Assert.Equal("Makola Fresh Market", (string?)data["name"]);
        Assert.Equal(HttpStatusCode.NotFound, (await box.Http.GetAsync("/orgs/no-such-shop")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await box.Http.GetAsync("/orgs/50%25off")).StatusCode);
        using var forged = new HttpRequestMessage(HttpMethod.Get, "/orgs/makola");
        forged.Headers.Add("X-Shopper-Org", Guid.CreateVersion7().ToString());
        var forgedAnswer = await box.Http.SendAsync(forged);
        Assert.True(JsonNode.DeepEquals(data, JsonNode.Parse(await forgedAnswer.Content.ReadAsStringAsync())));
        var wrong = new EnrollRequest(Guid.CreateVersion7(), code.Code, "Front till");
        Assert.False((await box.Http.PostAsJsonAsync("/devices/enroll", wrong)).IsSuccessStatusCode);
        var request = new EnrollRequest(register.Scope.OrgId, code.Code, "Front till");
        var enrolled = await box.Http.PostAsJsonAsync("/devices/enroll", request);
        Assert.Equal(HttpStatusCode.Created, enrolled.StatusCode);
        var device = JsonNode.Parse(await enrolled.Content.ReadAsStringAsync())!;
        Assert.NotNull(device["deviceId"]);
        Assert.NotNull(device["deviceToken"]);
        Assert.NotNull(device["receiptCodes"]);
        Assert.False((await box.Http.PostAsJsonAsync("/devices/enroll", request)).IsSuccessStatusCode);
    }
}
