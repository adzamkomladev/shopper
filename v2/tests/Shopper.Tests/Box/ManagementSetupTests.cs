using Shopper.Contracts;
using Shopper.Sync;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

public sealed class ManagementSetupTests
{
    [Fact]
    public async Task Owner_can_set_barcode_mapping_tax_registration_and_read_gateway_verification()
    {
        await using var database = await Database.EmptyAsync();
        var (_, register) = await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        using var client = new ShopClient(box.Address, new ServerTrust(null));
        var owner = await client.ManageAsync("ama@makola.test", "makola-owner", "");
        async Task<DeskView> Read(string section) => await client.DeskAsync(section, "", "", 0, owner.Token);
        var map = Assert.Single((await Read("mappings")).Actions, action => action.Key == "add");
        var fields = map.Fields.ToDictionary(field => field.Key, field => field.Value);
        fields["prefix"] = "21";
        fields["productStart"] = "2";
        fields["productLength"] = "5";
        fields["valueStart"] = "7";
        fields["valueLength"] = "5";
        fields["kind"] = "kg";
        fields["decimals"] = "3";
        var add = new DeskEdit("mappings", "add", Guid.CreateVersion7(), "", "", fields);
        await client.SubmitAsync(add, owner.Token);
        await client.SubmitAsync(add, owner.Token);
        Assert.Equal(
            "1",
            await database.OneAsync(
                $"SELECT count(*) FROM barcode_mapping WHERE org_id='{register.Scope.OrgId}' AND prefix=21 AND product_start=2 AND product_length=5 AND value_start=7 AND value_length=5 AND kind='weight' AND unit='kg' AND decimals=3"
            )
        );
        fields["prefix"] = "22";
        fields["valueStart"] = "6";
        await Assert.ThrowsAsync<ServerRefused>(() =>
            client.SubmitAsync(new DeskEdit("mappings", "add", Guid.CreateVersion7(), "", "", fields), owner.Token)
        );
        Assert.Equal(
            "0",
            await database.OneAsync($"SELECT count(*) FROM barcode_mapping WHERE org_id='{register.Scope.OrgId}' AND prefix=22")
        );
        var registration = Assert.Single((await Read("tax")).Rows, row =>
            row.Actions.Any(action => action.Key == "registration")
        );
        var tax = Assert.Single(registration.Actions, action => action.Key == "registration");
        fields = tax.Fields.ToDictionary(field => field.Key, field => field.Value);
        fields["tin"] = "C0012345678";
        fields["date"] = "2026-01-01";
        fields["mode"] = "exclusive";
        await client.SubmitAsync(
            new DeskEdit("tax", "registration", Guid.CreateVersion7(), registration.Id, registration.Version, fields),
            owner.Token
        );
        fields["mode"] = "inclusive";
        Assert.Equal(
            "CONFLICT",
            (
                await Assert.ThrowsAsync<ServerRefused>(() =>
                    client.SubmitAsync(
                        new DeskEdit("tax", "registration", Guid.CreateVersion7(), registration.Id, registration.Version, fields),
                        owner.Token
                    )
                )
            ).Code
        );
        Assert.Equal(
            "C0012345678|2026-01-01|exclusive",
            await database.OneAsync(
                $"SELECT concat_ws('|',tin,vat_registered_from,price_mode) FROM org WHERE id='{register.Scope.OrgId}'"
            )
        );
        var gateway = await Read("gateways");
        Assert.Contains(gateway.Rows, row =>
            (row.Title + row.Detail + row.Amount).Contains("paystack", StringComparison.OrdinalIgnoreCase)
        );
        Assert.Equal("kyc", (await Read("kyc")).Section);
        Assert.Equal("kyb", (await Read("kyb")).Section);
    }

    [Fact]
    public async Task Owner_can_restrict_and_then_restore_a_cashiers_branch_access()
    {
        await using var database = await Database.EmptyAsync();
        var (_, register) = await DemoRegister.CreateAsync(database);
        var cashier = await database.OneAsync("SELECT id FROM \"user\" WHERE email='efua@makola.test'");
        await using var box = await Box.StartAsync(database);
        using var client = new ShopClient(box.Address, new ServerTrust(null));
        var owner = await client.ManageAsync("ama@makola.test", "makola-owner", "");
        async Task<DeskRow> Row() =>
            Assert.Single((await client.DeskAsync("staff", "", "", 0, owner.Token)).Rows, row => row.Id == cashier);
        var row = await Row();
        Assert.Contains(row.Actions, action => action.Key == "branch");
        await client.SubmitAsync(
            new DeskEdit(
                "staff",
                "branch",
                Guid.CreateVersion7(),
                row.Id,
                row.Version,
                new() { ["branch"] = register.Scope.BranchId.ToString() }
            ),
            owner.Token
        );
        Assert.Equal(
            "1",
            await database.OneAsync(
                $"SELECT count(*) FROM member_branch b JOIN member m ON m.id=b.member_id WHERE m.user_id='{cashier}' AND b.branch_id='{register.Scope.BranchId}'"
            )
        );
        row = await Row();
        Assert.Contains(row.Actions, action => action.Key == "all");
        await client.SubmitAsync(new DeskEdit("staff", "all", Guid.CreateVersion7(), row.Id, row.Version, new()), owner.Token);
        Assert.Equal(
            "0",
            await database.OneAsync(
                $"SELECT count(*) FROM member_branch b JOIN member m ON m.id=b.member_id WHERE m.user_id='{cashier}'"
            )
        );
    }
}
