using Shopper.Contracts;
using Shopper.Sync;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

public sealed class ManagementBranchesTests
{
    [Fact]
    public async Task Branch_settings_validate_persist_and_reject_stale_edits()
    {
        await using var database = await Database.EmptyAsync();
        await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        using var client = new ShopClient(box.Address, new ServerTrust(null));
        var owner = await client.ManageAsync("ama@makola.test", "makola-owner", "");
        var view = await client.DeskAsync("branches", "", "", 0, owner.Token);
        var row = Assert.Single(view.Rows);
        var action = Assert.Single(row.Actions, a => a.Key == "edit");
        var values = action.Fields.ToDictionary(f => f.Key, f => f.Value);
        values["name"] = "Test branch revised";
        values["phones"] = "not-a-phone";
        await Assert.ThrowsAsync<ServerRefused>(() =>
            client.SubmitAsync(new DeskEdit("branches", "edit", Guid.CreateVersion7(), row.Id, row.Version, values), owner.Token)
        );
        values["phones"] = "0241239876";
        await client.SubmitAsync(
            new DeskEdit("branches", "edit", Guid.CreateVersion7(), row.Id, row.Version, values),
            owner.Token
        );
        Assert.Equal("Test branch revised", await database.OneAsync("SELECT name FROM branch"));
        Assert.Contains("9876", await database.OneAsync("SELECT array_to_string(alert_phones, ',') FROM branch"));
        values["name"] = "Stale branch";
        await Assert.ThrowsAsync<ServerRefused>(() =>
            client.SubmitAsync(new DeskEdit("branches", "edit", Guid.CreateVersion7(), row.Id, row.Version, values), owner.Token)
        );
        Assert.Equal("Test branch revised", await database.OneAsync("SELECT name FROM branch"));
        var fresh = Assert.Single((await client.DeskAsync("branches", "", "", 0, owner.Token)).Rows);
        var fulfilment = Assert.Single(fresh.Actions, a => a.Key == "fulfilment");
        var settings = fulfilment.Fields.ToDictionary(f => f.Key, f => f.Value);
        settings["pickup"] = "yes";
        settings["delivery"] = "yes";
        settings["fee"] = "3.25";
        settings["opens"] = "09:00";
        settings["closes"] = "18:00";
        settings["minutes"] = "30";
        settings["capacity"] = "12";
        settings["lead"] = "45";
        await client.SubmitAsync(
            new DeskEdit("branches", "fulfilment", Guid.CreateVersion7(), fresh.Id, fresh.Version, settings),
            owner.Token
        );
        Assert.Equal("32500", await database.OneAsync("SELECT delivery_fee FROM branch_fulfilment"));
        Assert.Equal("30", await database.OneAsync("SELECT slot_minutes FROM branch_fulfilment"));
        Assert.Equal("12", await database.OneAsync("SELECT slot_capacity FROM branch_fulfilment"));
        Assert.Equal("45", await database.OneAsync("SELECT lead_minutes FROM branch_fulfilment"));
        var audit = string.Join(
            " ",
            await database.RowsAsync("SELECT payload::text FROM audit_log WHERE command='management.change'")
        );
        Assert.DoesNotContain("0241239876", audit);
    }
}
