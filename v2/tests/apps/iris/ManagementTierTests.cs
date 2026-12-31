using Shopper.Contracts;
using Shopper.Sync;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

public sealed class ManagementTierTests
{
    [Fact]
    public async Task Owner_adds_edits_and_archives_a_tier_once_without_granting_cashiers_access()
    {
        await using var database = await Database.EmptyAsync();
        await DemoRegister.CreateAsync(database);
        await database.RunAsync(
            """
            DELETE FROM role_permission WHERE role_id=(SELECT id FROM role WHERE name='cashier')
              AND permission_id=(SELECT id FROM permission WHERE code='customer.manage');
            """
        );
        await using var box = await Box.StartAsync(database);
        using var client = new ShopClient(box.Address, new ServerTrust(null));
        var owner = await client.ManageAsync("ama@makola.test", "makola-owner", "");
        var before = int.Parse(await database.OneAsync("SELECT count(*) FROM audit_log WHERE command='management.change'"));
        var view = await client.DeskAsync("tiers", "", "", 0, owner.Token);
        var add = Assert.Single(view.Actions, action => action.Key == "add");
        var fields = add.Fields.ToDictionary(field => field.Key, field => field.Value);
        fields["name"] = "Gold";
        fields["spend"] = "5000.00";
        fields["earn"] = "0";
        await Assert.ThrowsAsync<ServerRefused>(() =>
            client.SubmitAsync(new DeskEdit("tiers", "add", Guid.CreateVersion7(), "", "", fields), owner.Token)
        );
        fields["earn"] = "10001";
        await Assert.ThrowsAsync<ServerRefused>(() =>
            client.SubmitAsync(new DeskEdit("tiers", "add", Guid.CreateVersion7(), "", "", fields), owner.Token)
        );
        fields["earn"] = "250";
        var request = new DeskEdit("tiers", "add", Guid.CreateVersion7(), "", "", fields);
        await client.SubmitAsync(request, owner.Token);
        await client.SubmitAsync(request, owner.Token);
        Assert.Equal("1", await database.OneAsync("SELECT count(*) FROM loyalty_tier WHERE name='Gold'"));
        Assert.Equal("50000000", await database.OneAsync("SELECT min_spend FROM loyalty_tier WHERE name='Gold'"));
        Assert.Equal("250", await database.OneAsync("SELECT earn_bps FROM loyalty_tier WHERE name='Gold'"));
        var row = Assert.Single((await client.DeskAsync("tiers", "Gold", "", 0, owner.Token)).Rows);
        var edit = Assert.Single(row.Actions, action => action.Key == "edit");
        var revised = edit.Fields.ToDictionary(field => field.Key, field => field.Value);
        revised["name"] = "Gold Plus";
        revised["spend"] = "6000.00";
        revised["earn"] = "300";
        await client.SubmitAsync(new DeskEdit("tiers", "edit", Guid.CreateVersion7(), row.Id, row.Version, revised), owner.Token);
        Assert.Equal("60000000", await database.OneAsync("SELECT min_spend FROM loyalty_tier WHERE name='Gold Plus'"));
        Assert.Equal("300", await database.OneAsync("SELECT earn_bps FROM loyalty_tier WHERE name='Gold Plus'"));
        await Assert.ThrowsAsync<ServerRefused>(() =>
            client.SubmitAsync(new DeskEdit("tiers", "edit", Guid.CreateVersion7(), row.Id, row.Version, revised), owner.Token)
        );
        row = Assert.Single((await client.DeskAsync("tiers", "Gold Plus", "", 0, owner.Token)).Rows);
        Assert.Contains(row.Actions, action => action.Key == "archive");
        var archive = new DeskEdit("tiers", "archive", Guid.CreateVersion7(), row.Id, row.Version, new());
        await client.SubmitAsync(archive, owner.Token);
        await client.SubmitAsync(archive, owner.Token);
        Assert.Empty((await client.DeskAsync("tiers", "Gold Plus", "", 0, owner.Token)).Rows);
        Assert.Equal(
            "1",
            await database.OneAsync("SELECT count(*) FROM loyalty_tier WHERE name='Gold Plus' AND archived_at IS NOT NULL")
        );
        Assert.Equal(
            before + 3,
            int.Parse(await database.OneAsync("SELECT count(*) FROM audit_log WHERE command='management.change'"))
        );
        var cashier = await client.ManageAsync("efua@makola.test", "makola-cashier", "");
        await Assert.ThrowsAsync<ServerRefused>(() => client.DeskAsync("tiers", "", "", 0, cashier.Token));
    }
}
