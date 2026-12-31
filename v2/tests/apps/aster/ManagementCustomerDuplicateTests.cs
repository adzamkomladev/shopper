using Shopper.Contracts;
using Shopper.Sync;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

public sealed class ManagementCustomerDuplicateTests
{
    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public async Task Identical_profiles_merge_only_when_the_recipient_is_unambiguous(int profiles)
    {
        await using var db = await Database.EmptyAsync();
        var (_, register) = await DemoRegister.CreateAsync(db);
        var org = register.Scope.OrgId;
        var duplicate = await db.OneAsync("SELECT id FROM customer WHERE name='Kofi Asare'");
        var winner = Guid.CreateVersion7();
        var other = Guid.CreateVersion7();
        await db.RunAsync(
            $"""
            INSERT INTO customer(id,org_id,name,phone) VALUES ('{winner}','{org}','Kofi Asare','0205556677');
            INSERT INTO credit_entry(org_id,customer_id,kind,amount,reason,occurred_at) VALUES ('{org}','{duplicate}','transfer',300000,'fixture',now());
            INSERT INTO loyalty_entry(org_id,customer_id,reason,points,occurred_at) VALUES ('{org}','{duplicate}','transfer',7,now());
            """
        );
        if (profiles == 3)
            await db.RunAsync($"INSERT INTO customer(id,org_id,name,phone) VALUES ('{other}','{org}','Kofi Asare','0205556677')");
        await using var box = await Box.StartAsync(db);
        using var client = new ShopClient(box.Address, new ServerTrust(null));
        var owner = await client.ManageAsync("ama@makola.test", "makola-owner", "");
        var row = Assert.Single((await client.DeskAsync("customers", "Kofi", "", 0, owner.Token)).Rows, r => r.Id == duplicate);
        var edit = new DeskEdit(
            "customers",
            "merge",
            Guid.CreateVersion7(),
            row.Id,
            row.Version,
            new() { ["phone"] = "0205556677", ["name"] = "Kofi Asare" }
        );
        if (profiles == 3)
        {
            await Assert.ThrowsAsync<ServerRefused>(() => client.SubmitAsync(edit, owner.Token));
            Assert.Equal(
                "0",
                await db.OneAsync(
                    $"SELECT count(*) FROM customer WHERE id IN ('{duplicate}','{winner}','{other}') AND archived_at IS NOT NULL"
                )
            );
            Assert.Equal(
                "1|1",
                await db.OneAsync(
                    $"SELECT concat_ws('|',(SELECT count(*) FROM credit_entry WHERE customer_id IN ('{duplicate}','{winner}','{other}')),(SELECT count(*) FROM loyalty_entry WHERE customer_id IN ('{duplicate}','{winner}','{other}')))"
                )
            );
            return;
        }
        await client.SubmitAsync(edit, owner.Token);
        await client.SubmitAsync(edit, owner.Token);
        Assert.Equal(
            winner.ToString(),
            await db.OneAsync($"SELECT merged_into_id FROM customer WHERE id='{duplicate}' AND archived_at IS NOT NULL")
        );
        Assert.Equal(
            "300000|0|7|0",
            await db.OneAsync(
                $"SELECT concat_ws('|',(SELECT sum(amount) FROM credit_entry WHERE customer_id='{winner}'),(SELECT sum(amount) FROM credit_entry WHERE customer_id='{duplicate}'),(SELECT sum(points) FROM loyalty_entry WHERE customer_id='{winner}'),(SELECT sum(points) FROM loyalty_entry WHERE customer_id='{duplicate}'))"
            )
        );
    }
}
