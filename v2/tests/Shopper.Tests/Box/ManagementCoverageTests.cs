using Shopper.Contracts;
using Shopper.Sync;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

public sealed class ManagementCoverageTests
{
    [Fact]
    public async Task Owner_can_open_all_authorized_sections_and_edit_policy_and_return_inputs()
    {
        await using var database = await Database.EmptyAsync();
        var (_, register) = await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        using var client = new ShopClient(box.Address, new ServerTrust(null));
        var owner = await client.ManageAsync("ama@makola.test", "makola-owner", "");
        var first = await client.DeskAsync("", "", "", 0, owner.Token);
        string[] required = ["policies", "ageing", "roles", "devices", "returns", "integrity", "products", "statements"];
        Assert.All(required, section => Assert.Contains(first.Sections, item => item.Value == section));
        foreach (var section in first.Sections)
            Assert.Equal(section.Value, (await client.DeskAsync(section.Value, "", "", 0, owner.Token)).Section);
        var policies = await client.DeskAsync("policies", "", "", 0, owner.Token);
        var row = Assert.Single(policies.Rows, item => item.Id == register.Scope.OrgId.ToString());
        var credit = Assert.Single(row.Actions, action => action.Key == "credit");
        var values = credit.Fields.ToDictionary(field => field.Key, field => field.Value);
        values["days"] = "45";
        values["interest"] = "350";
        var edit = new DeskEdit("policies", "credit", Guid.CreateVersion7(), row.Id, row.Version, values);
        await client.SubmitAsync(edit, owner.Token);
        await client.SubmitAsync(edit, owner.Token);
        Assert.Equal(
            "45|350",
            await database.OneAsync(
                $"SELECT concat_ws('|',credit_terms_days,credit_interest_bps) FROM org WHERE id='{register.Scope.OrgId}'"
            )
        );
        var returns = await client.DeskAsync("returns", "", "", 0, owner.Token);
        var input = Assert.Single(returns.Actions, action => action.Key == "input");
        values = input.Fields.ToDictionary(field => field.Key, field => field.Value);
        values["period"] = "2026-11";
        values["vat"] = "1.25";
        values["nhil"] = "0.50";
        values["getfund"] = "0.30";
        var saved = new DeskEdit("returns", "input", Guid.CreateVersion7(), "", "", values);
        await client.SubmitAsync(saved, owner.Token);
        await client.SubmitAsync(saved, owner.Token);
        Assert.Equal(
            "12500|5000|3000",
            await database.OneAsync(
                $"SELECT concat_ws('|',input_vat,input_nhil,input_getfund) FROM vat_return WHERE org_id='{register.Scope.OrgId}' AND period='2026-11'"
            )
        );
        Assert.Contains((await client.DeskAsync("returns", "", "2026-11-01", 0, owner.Token)).Rows, item =>
            item.Detail.Contains("1.25")
        );
        var past = await client.DeskAsync("returns", "", "2026-11-01", 0, owner.Token);
        var recorded = Assert.Single(past.Rows, item => item.Title == "2026-11");
        var correct = Assert.Single(recorded.Actions, action => action.Key == "edit");
        var changes = correct.Fields.ToDictionary(field => field.Key, field => field.Value);
        Assert.Equal("1.25", changes["vat"]);
        Assert.Equal("0.50", changes["nhil"]);
        Assert.Equal("0.30", changes["getfund"]);
        changes["vat"] = "2.00";
        await client.SubmitAsync(
            new DeskEdit("returns", "edit", Guid.CreateVersion7(), recorded.Id, recorded.Version, changes),
            owner.Token
        );
        Assert.Equal(
            "20000",
            await database.OneAsync(
                $"SELECT input_vat FROM vat_return WHERE org_id='{register.Scope.OrgId}' AND period='2026-11'"
            )
        );
        changes["vat"] = "3.00";
        await Assert.ThrowsAsync<ServerRefused>(() =>
            client.SubmitAsync(
                new DeskEdit("returns", "edit", Guid.CreateVersion7(), recorded.Id, recorded.Version, changes),
                owner.Token
            )
        );
        Assert.Equal(
            "20000",
            await database.OneAsync(
                $"SELECT input_vat FROM vat_return WHERE org_id='{register.Scope.OrgId}' AND period='2026-11'"
            )
        );
        var cashier = await client.ManageAsync("efua@makola.test", "makola-cashier", "");
        var limited = await client.DeskAsync("", "", "", 0, cashier.Token);
        Assert.DoesNotContain(limited.Sections, item => item.Value is "policies" or "returns");
        await Assert.ThrowsAsync<ServerRefused>(() =>
            client.SubmitAsync(new DeskEdit("returns", "input", Guid.CreateVersion7(), "", "", values), cashier.Token)
        );
    }
}
