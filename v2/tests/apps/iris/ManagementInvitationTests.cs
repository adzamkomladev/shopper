using Shopper.Contracts;
using Shopper.Sync;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

public sealed class ManagementInvitationTests
{
    [Fact]
    public async Task Staff_invitation_mail_opens_a_link_and_can_be_accepted_only_once()
    {
        await using var database = await Database.EmptyAsync();
        var (_, register) = await DemoRegister.CreateAsync(database);
        using var provider = new FakePaystack();
        await using var box = await Box.StartAsync(database);
        await SignupTests.EnableAsync(box, provider);
        using var client = new ShopClient(box.Address, new ServerTrust(null));
        var owner = await client.ManageAsync("ama@makola.test", "makola-owner", "makola");
        var staff = await client.DeskAsync("staff", "", "", 0, owner.Token);
        var action = Assert.Single(staff.Actions, item => item.Key == "invite");
        var fields = action.Fields.ToDictionary(field => field.Key, field => field.Value);
        var role = await database.OneAsync("SELECT id FROM role WHERE name='cashier'");
        fields["email"] = "new.cashier@example.test";
        fields["role"] = role;
        var request = new DeskEdit("staff", "invite", Guid.CreateVersion7(), "", "", fields);
        await client.SubmitAsync(request, owner.Token);
        await client.SubmitAsync(request, owner.Token);
        await Until.TrueAsync(() => Task.FromResult(provider.Asked.Any(call => call.Path == "/emails")), () => box.Log);
        var text = (string)provider.Asked.Single(call => call.Path == "/emails").Body!["text"]!;
        var link = new Uri(text.Split('\n').Single(line => line.StartsWith(box.Address.ToString(), StringComparison.Ordinal)));
        Assert.Equal("/accept-invitation", link.AbsolutePath);
        var values = link
            .Query.TrimStart('?')
            .Split('&')
            .Select(part => part.Split('=', 2))
            .ToDictionary(part => part[0], part => Uri.UnescapeDataString(part[1]));
        using var guest = new Browser(box.Address);
        Assert.Equal(System.Net.HttpStatusCode.OK, await guest.StatusAsync(link.PathAndQuery));
        var id = values["id"];
        var form = new
        {
            token = values["token"],
            name = "New Cashier",
            password = "fresh-cashier-pass",
        };
        await guest.PostAsync($"/accept-invitation/{id}", form);
        Assert.Equal("accepted", await database.OneAsync($"SELECT status FROM invitation WHERE id='{id}'"));
        Assert.Equal(
            "1",
            await database.OneAsync(
                $"SELECT count(*) FROM member m JOIN \"user\" u ON u.id=m.user_id AND u.org_id=m.org_id WHERE m.org_id='{register.Scope.OrgId}' AND u.email='new.cashier@example.test' AND m.role_id='{role}'"
            )
        );
        await guest.PostAsync($"/accept-invitation/{id}", form);
        Assert.Equal("1", await database.OneAsync("SELECT count(*) FROM \"user\" WHERE email='new.cashier@example.test'"));
        Assert.Equal("1", await database.OneAsync("SELECT count(*) FROM invitation WHERE email='new.cashier@example.test'"));
    }

    [Fact]
    public async Task Owner_can_cancel_a_pending_invitation_once()
    {
        await using var database = await Database.EmptyAsync();
        await DemoRegister.CreateAsync(database);
        using var provider = new FakePaystack();
        await using var box = await Box.StartAsync(database);
        await SignupTests.EnableAsync(box, provider);
        using var client = new ShopClient(box.Address, new ServerTrust(null));
        var owner = await client.ManageAsync("ama@makola.test", "makola-owner", "makola");
        var staff = await client.DeskAsync("staff", "", "", 0, owner.Token);
        var invite = Assert.Single(staff.Actions, item => item.Key == "invite");
        var fields = invite.Fields.ToDictionary(field => field.Key, field => field.Value);
        fields["email"] = "pending@example.test";
        fields["role"] = await database.OneAsync("SELECT id FROM role WHERE name='cashier'");
        await client.SubmitAsync(new DeskEdit("staff", "invite", Guid.CreateVersion7(), "", "", fields), owner.Token);
        var id = await database.OneAsync("SELECT id FROM invitation WHERE email='pending@example.test'");
        var row = Assert.Single((await client.DeskAsync("invitations", "", "", 0, owner.Token)).Rows, item => item.Id == id);
        Assert.Contains(row.Actions, action => action.Key == "cancel");
        var cancel = new DeskEdit("invitations", "cancel", Guid.CreateVersion7(), row.Id, row.Version, new());
        await client.SubmitAsync(cancel, owner.Token);
        await client.SubmitAsync(cancel, owner.Token);
        Assert.Equal("cancelled", await database.OneAsync($"SELECT status FROM invitation WHERE id='{id}'"));
    }
}
