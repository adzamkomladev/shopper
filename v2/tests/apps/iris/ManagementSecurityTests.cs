using Shopper.Contracts;
using Shopper.Sync;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

public sealed class ManagementSecurityTests
{
    [Fact]
    public async Task Revoking_a_device_blocks_the_next_authenticated_request()
    {
        await using var database = await Database.EmptyAsync();
        var (_, register) = await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        using var ownerClient = new ShopClient(box.Address, new ServerTrust(null));
        using var till = new ShopClient(
            box.Address,
            new ServerTrust(null),
            new DeviceCredential(register.Scope.DeviceId, register.Token)
        );
        var owner = await ownerClient.ManageAsync("ama@makola.test", "makola-owner", "");
        await till.StaffAsync();
        var row = Assert.Single((await ownerClient.DeskAsync("devices", "", "", 0, owner.Token)).Rows, item =>
            item.Id == register.Scope.DeviceId.ToString()
        );
        Assert.Contains(row.Actions, action => action.Key == "revoke");
        await ownerClient.SubmitAsync(
            new DeskEdit("devices", "revoke", Guid.CreateVersion7(), row.Id, row.Version, new()),
            owner.Token
        );
        await Assert.ThrowsAsync<ServerRefused>(() => till.StaffAsync());
        Assert.Equal(
            "1",
            await database.OneAsync(
                $"SELECT count(*) FROM device_credential WHERE device_id='{register.Scope.DeviceId}' AND revoked_at IS NOT NULL"
            )
        );
    }

    [Fact]
    public async Task Cloning_a_role_allows_permission_edits_but_protected_roles_stay_protected()
    {
        await using var database = await Database.EmptyAsync();
        await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        using var client = new ShopClient(box.Address, new ServerTrust(null));
        var owner = await client.ManageAsync("ama@makola.test", "makola-owner", "");
        async Task<DeskView> Roles() => await client.DeskAsync("roles", "", "", 0, owner.Token);
        var protectedId = await database.OneAsync("SELECT id FROM role WHERE protected_owner=true");
        var protectedRole = Assert.Single((await Roles()).Rows, row => row.Id == protectedId);
        Assert.DoesNotContain(protectedRole.Actions, action => action.Key == "remove");
        var roleId = await database.OneAsync("SELECT r.id FROM role r WHERE r.name='cashier'");
        var role = Assert.Single((await Roles()).Rows, row => row.Id == roleId);
        Assert.Contains(role.Actions, action => action.Key == "copy");
        var copy = new DeskEdit("roles", "copy", Guid.CreateVersion7(), role.Id, role.Version, new() { ["name"] = "Day 4 copy" });
        await client.SubmitAsync(copy, owner.Token);
        var copiedId = await database.OneAsync("SELECT id FROM role WHERE name='Day 4 copy'");
        var copied = Assert.Single((await Roles()).Rows, row => row.Id == copiedId);
        var remove = Assert.Single(copied.Actions, action => action.Key == "remove");
        var permission = Assert.Single(remove.Fields, field => field.Key == "permission").Options!.First().Value;
        await client.SubmitAsync(
            new DeskEdit(
                "roles",
                "remove",
                Guid.CreateVersion7(),
                copied.Id,
                copied.Version,
                new() { ["permission"] = permission }
            ),
            owner.Token
        );
        Assert.Equal(
            "0",
            await database.OneAsync(
                $"SELECT count(*) FROM role_permission rp JOIN permission p ON p.id=rp.permission_id WHERE rp.role_id='{copiedId}' AND p.code='{permission}'"
            )
        );
        await Assert.ThrowsAsync<ServerRefused>(() =>
            client.SubmitAsync(
                new DeskEdit(
                    "roles",
                    "remove",
                    Guid.CreateVersion7(),
                    protectedRole.Id,
                    protectedRole.Version,
                    new() { ["permission"] = permission }
                ),
                owner.Token
            )
        );
    }

    [Fact]
    public async Task Integrity_section_flags_a_tampered_audit_payload()
    {
        await using var database = await Database.EmptyAsync();
        await DemoRegister.CreateAsync(database);
        await database.RunAsync(
            "SET session_replication_role=replica; UPDATE audit_log SET payload='{}'::jsonb WHERE chain_seq=1"
        );
        await using var box = await Box.StartAsync(database);
        using var client = new ShopClient(box.Address, new ServerTrust(null));
        var owner = await client.ManageAsync("ama@makola.test", "makola-owner", "");
        var view = await client.DeskAsync("integrity", "", "", 0, owner.Token);
        Assert.Contains(view.Rows, row => row.Amount == "Mismatch");
    }
}
