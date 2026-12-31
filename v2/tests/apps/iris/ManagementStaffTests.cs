using Shopper.Contracts;
using Shopper.Sync;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

public sealed class ManagementStaffTests
{
    [Fact]
    public async Task Owner_unlocks_then_deactivates_a_staff_member_and_their_access_ends()
    {
        await using var database = await Database.EmptyAsync();
        var (_, register) = await DemoRegister.CreateAsync(database);
        var cashier = await database.OneAsync("SELECT id FROM \"user\" WHERE email='efua@makola.test'");
        await database.RunAsync(
            $"UPDATE cashier_pin SET attempts=5,locked_until=now()+interval '1 hour' WHERE user_id='{cashier}'; UPDATE \"user\" SET password_attempts=5,password_locked_until=now()+interval '1 hour' WHERE id='{cashier}'"
        );
        await using var box = await Box.StartAsync(database);
        using var client = new ShopClient(box.Address, new ServerTrust(null));
        var owner = await client.ManageAsync("ama@makola.test", "makola-owner", "");
        async Task<DeskRow> Staff() =>
            Assert.Single((await client.DeskAsync("staff", "", "", 0, owner.Token)).Rows, row => row.Id == cashier);
        async Task Act(string action)
        {
            var row = await Staff();
            Assert.Contains(row.Actions, item => item.Key == action);
            var edit = new DeskEdit("staff", action, Guid.CreateVersion7(), row.Id, row.Version, new());
            await client.SubmitAsync(edit, owner.Token);
            await client.SubmitAsync(edit, owner.Token);
        }
        await Act("unlock");
        Assert.Equal(
            "0|t|0|t",
            await database.OneAsync(
                $"SELECT concat_ws('|',c.attempts,c.locked_until IS NULL,u.password_attempts,u.password_locked_until IS NULL) FROM cashier_pin c JOIN \"user\" u ON u.id=c.user_id WHERE u.id='{cashier}'"
            )
        );
        var token = await client.ManageAsync("efua@makola.test", "makola-cashier", "");
        await Act("deactivate");
        Assert.Equal(
            "True",
            await database.OneAsync(
                $"SELECT deactivated_at IS NOT NULL FROM member WHERE org_id='{register.Scope.OrgId}' AND user_id='{cashier}'"
            )
        );
        await Assert.ThrowsAsync<ServerRefused>(() => client.DeskAsync("", "", "", 0, token.Token));
        await Assert.ThrowsAsync<ServerRefused>(() => client.ManageAsync("efua@makola.test", "makola-cashier", ""));
    }

    [Fact]
    public async Task Owner_can_change_their_pin_and_the_audit_contains_neither_pin_nor_hash()
    {
        await using var database = await Database.EmptyAsync();
        var (shop, register) = await DemoRegister.CreateAsync(database);
        var ownerId = await database.OneAsync("SELECT id FROM \"user\" WHERE email='ama@makola.test'");
        await using var box = await Box.StartAsync(database);
        using var client = new ShopClient(box.Address, new ServerTrust(null));
        var owner = await client.ManageAsync("ama@makola.test", "makola-owner", "");
        var row = Assert.Single((await client.DeskAsync("staff", "", "", 0, owner.Token)).Rows, item => item.Id == ownerId);
        Assert.Contains(row.Actions, action => action.Key == "pin");
        await client.SubmitAsync(
            new DeskEdit("staff", "pin", Guid.CreateVersion7(), row.Id, row.Version, new() { ["pin"] = "4381" }),
            owner.Token
        );
        var session = await register.SignInAsync(shop, database, "Ama Owusu", "4381");
        Assert.Equal(ownerId, session.UserId.ToString());
        var hash = await database.OneAsync($"SELECT pin_hash FROM cashier_pin WHERE user_id='{ownerId}'");
        Assert.Equal(
            "0",
            await database.OneAsync(
                $"SELECT count(*) FROM audit_log WHERE payload::text LIKE '%4381%' OR payload::text LIKE '%{hash}%'"
            )
        );
    }

    [Fact]
    public async Task Pin_change_replays_safely_without_a_fast_digest_and_rejects_an_old_draft()
    {
        await using var database = await Database.EmptyAsync();
        await DemoRegister.CreateAsync(database);
        var ownerId = await database.OneAsync("SELECT id FROM \"user\" WHERE email='ama@makola.test'");
        await using var box = await Box.StartAsync(database);
        using var client = new ShopClient(box.Address, new ServerTrust(null));
        var owner = await client.ManageAsync("ama@makola.test", "makola-owner", "");
        var row = Assert.Single((await client.DeskAsync("staff", "", "", 0, owner.Token)).Rows, item => item.Id == ownerId);
        var request = new DeskEdit("staff", "pin", Guid.CreateVersion7(), row.Id, row.Version, new() { ["pin"] = "4381" });
        await client.SubmitAsync(request, owner.Token);
        var digest = await database.OneAsync($"SELECT digest FROM management_request WHERE id='{request.RequestId}'");
        var parts = digest.Split(':');
        Assert.Equal(2, parts.Length);
        Assert.Equal(32, parts[0].Length);
        Assert.Equal(128, parts[1].Length);
        Assert.True(parts.All(part => part.All(c => char.IsAsciiHexDigitLower(c))));
        await client.SubmitAsync(request, owner.Token);
        var changed = request with { Values = new() { ["pin"] = "4382" } };
        Assert.Equal("CONFLICT", (await Assert.ThrowsAsync<ServerRefused>(() => client.SubmitAsync(changed, owner.Token))).Code);
        var stale = new DeskEdit("staff", "pin", Guid.CreateVersion7(), row.Id, row.Version, new() { ["pin"] = "4383" });
        Assert.Equal("CONFLICT", (await Assert.ThrowsAsync<ServerRefused>(() => client.SubmitAsync(stale, owner.Token))).Code);
    }
}
