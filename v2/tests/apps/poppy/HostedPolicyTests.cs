using System.Net;
using Shopper.Contracts;
using Shopper.Sync;
using Shopper.Tests.Support;

namespace Shopper.Tests.Hosted;

public sealed class HostedPolicyTests
{
    [Fact]
    public async Task Hosted_billing_applies_without_a_public_url()
    {
        await using var db = await Database.EmptyAsync();
        var (shop, register) = await DemoRegister.CreateAsync(db);
        var manager = await register.SignInAsync(shop, db, "Yaw Boateng", "1357");
        var product = await db.OneAsync("SELECT id FROM product WHERE sku = 'MILO-400'");
        await db.RunAsync(
            $"INSERT INTO subscription(org_id,billing_day,next_invoice_on,status) VALUES ('{register.Scope.OrgId}',1,current_date,'read_only')"
        );
        await using var api = await Box.StartHostAsync(db, "poppy");
        var response = await api.SendAsync(
            HttpMethod.Post,
            $"/api/prices/{product}",
            new SetPriceRequest(700_000, "New delivery"),
            register,
            manager.Token
        );
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Contains("outstanding balance", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task A_manager_must_always_select_a_shop()
    {
        await using var db = await Database.EmptyAsync();
        await DemoRegister.CreateAsync(db);
        await using var api = await Box.StartHostAsync(db, "poppy");
        using var result = await api.SendAsync(
            HttpMethod.Post,
            "/api/manage/login",
            new DeskCredentials("ama@makola.test", "makola-owner", ""),
            null
        );
        Assert.Equal(HttpStatusCode.BadRequest, result.StatusCode);
    }

    [Fact]
    public async Task Hosted_shops_cannot_create_local_passwords_even_without_a_mail_origin()
    {
        await using var db = await Database.EmptyAsync();
        await DemoRegister.CreateAsync(db);
        await using var api = await Box.StartHostAsync(db, "poppy");
        using var client = new ShopClient(api.Address, new ServerTrust(null));
        var owner = await client.ManageAsync("ama@makola.test", "makola-owner", "makola");
        var staff = await client.DeskAsync("staff", "", "", 0, owner.Token);
        Assert.DoesNotContain(staff.Actions, action => action.Key == "create");
        var edit = new DeskEdit("staff", "create", Guid.CreateVersion7(), "", "", new());
        Assert.Equal("FORBIDDEN", (await Assert.ThrowsAsync<ServerRefused>(() => client.SubmitAsync(edit, owner.Token))).Code);
    }

    [Theory]
    [InlineData("iris")]
    [InlineData("dahlia")]
    public async Task Staff_sign_in_never_defaults_to_the_first_organisation(string app)
    {
        await using var db = await Database.EmptyAsync();
        await DemoRegister.CreateAsync(db);
        await using var host = await Box.StartHostAsync(db, app);
        using var staff = new Browser(host.Address);
        var page = await staff.ReadAsync("/sign-in");
        Assert.DoesNotContain("Makola Fresh Market", page);
        Assert.Contains(
            "Enter your shop code",
            await staff.PostAsync("/sign-in", new { email = "ama@makola.test", password = "makola-owner" })
        );
    }
}
