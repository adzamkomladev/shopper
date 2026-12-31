using Shopper.Contracts;
using Shopper.Sync;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

public sealed class ManagementBranchLifecycleTests
{
    [Fact]
    public async Task Owner_moves_and_removes_an_unused_branch_but_cannot_remove_a_branch_used_by_a_till()
    {
        await using var database = await Database.EmptyAsync();
        var (_, register) = await DemoRegister.CreateAsync(database);
        await database.RunAsync(
            """
            INSERT INTO store(org_id,name,opens_at,closes_at) SELECT org_id,'Second store','07:00','21:00' FROM store LIMIT 1;
            INSERT INTO branch(org_id,store_id,name) SELECT org_id,id,'Unused branch' FROM store WHERE name='Second store';
            """
        );
        await using var box = await Box.StartAsync(database);
        using var client = new ShopClient(box.Address, new ServerTrust(null));
        var owner = await client.ManageAsync("ama@makola.test", "makola-owner", "");
        var row = Assert.Single((await client.DeskAsync("branches", "Unused branch", "", 0, owner.Token)).Rows);
        var move = Assert.Single(row.Actions, a => a.Key == "move");
        var store = Assert.Single(move.Fields, f => f.Key == "store");
        var original = await database.OneAsync($"SELECT store_id FROM branch WHERE id='{register.Scope.BranchId}'");
        Assert.Contains(store.Options!, option => option.Value == original);
        await client.SubmitAsync(
            new DeskEdit("branches", "move", Guid.CreateVersion7(), row.Id, row.Version, new() { ["store"] = original }),
            owner.Token
        );
        Assert.Equal(original, await database.OneAsync($"SELECT store_id FROM branch WHERE id='{row.Id}'"));
        var fresh = Assert.Single((await client.DeskAsync("branches", "Unused branch", "", 0, owner.Token)).Rows);
        Assert.Contains(fresh.Actions, a => a.Key == "remove");
        await client.SubmitAsync(
            new DeskEdit("branches", "remove", Guid.CreateVersion7(), fresh.Id, fresh.Version, new()),
            owner.Token
        );
        Assert.Equal("0", await database.OneAsync($"SELECT count(*) FROM branch WHERE id='{row.Id}'"));
        var used = Assert.Single((await client.DeskAsync("branches", "Makola Junction", "", 0, owner.Token)).Rows);
        await Assert.ThrowsAsync<ServerRefused>(() =>
            client.SubmitAsync(
                new DeskEdit("branches", "remove", Guid.CreateVersion7(), used.Id, used.Version, new()),
                owner.Token
            )
        );
        Assert.Equal("1", await database.OneAsync($"SELECT count(*) FROM branch WHERE id='{used.Id}'"));
    }
}
