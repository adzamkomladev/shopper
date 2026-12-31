using Shopper.Contracts;
using Shopper.Sync;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

public sealed class ManagementOperationsTests
{
    [Fact]
    public async Task Owner_can_schedule_statements_configure_online_orders_and_start_export()
    {
        await using var database = await Database.EmptyAsync();
        var (_, register) = await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        using var client = new ShopClient(box.Address, new ServerTrust(null));
        var owner = await client.ManageAsync("ama@makola.test", "makola-owner", "");
        async Task<DeskView> Read(string section) => await client.DeskAsync(section, "", "", 0, owner.Token);
        async Task Submit(string section, string action, DeskRow? row, Dictionary<string, string> values)
        {
            var available = row?.Actions ?? (await Read(section)).Actions;
            Assert.Contains(available, item => item.Key == action);
            var edit = new DeskEdit(section, action, Guid.CreateVersion7(), row?.Id ?? "", row?.Version ?? "", values);
            await client.SubmitAsync(edit, owner.Token);
            await client.SubmitAsync(edit, owner.Token);
        }
        var policy = Assert.Single((await Read("policies")).Rows, row => row.Id == register.Scope.OrgId.ToString());
        await Submit(
            "policies",
            "statements",
            policy,
            new()
            {
                ["schedule"] = "monthly",
                ["day"] = "12",
                ["channels"] = "both",
                ["minimum"] = "5.25",
            }
        );
        Assert.Equal(
            "monthly|12|email,sms|52500",
            await database.OneAsync(
                $"SELECT concat_ws('|',statement_schedule,statement_day,array_to_string(ARRAY(SELECT unnest(statement_channels) ORDER BY 1),','),statement_min_balance) FROM org WHERE id='{register.Scope.OrgId}'"
            )
        );
        var online = Assert.Single((await Read("online")).Rows, row => row.Id == register.Scope.OrgId.ToString());
        await Submit("online", "edit", online, new() { ["enabled"] = "yes", ["buffer"] = "2" });
        Assert.Equal(
            "t|2000",
            await database.OneAsync(
                $"SELECT concat_ws('|',online_orders,online_buffer) FROM org WHERE id='{register.Scope.OrgId}'"
            )
        );
        await Submit("exports", "start", null, new());
        Assert.Equal("1", await database.OneAsync($"SELECT count(*) FROM export_job WHERE org_id='{register.Scope.OrgId}'"));
    }

    [Fact]
    public async Task Cashier_without_customer_read_cannot_open_customer_management()
    {
        await using var database = await Database.EmptyAsync();
        await DemoRegister.CreateAsync(database);
        await database.RunAsync(
            """
            DELETE FROM role_permission WHERE role_id=(SELECT r.id FROM role r WHERE r.name='cashier')
            AND permission_id=(SELECT p.id FROM permission p WHERE p.code='customer.read')
            """
        );
        await using var box = await Box.StartAsync(database);
        using var client = new ShopClient(box.Address, new ServerTrust(null));
        var cashier = await client.ManageAsync("efua@makola.test", "makola-cashier", "");
        var desk = await client.DeskAsync("", "", "", 0, cashier.Token);
        Assert.DoesNotContain(desk.Sections, item => item.Value == "customers");
        await Assert.ThrowsAsync<ServerRefused>(() => client.DeskAsync("customers", "", "", 0, cashier.Token));
    }
}
