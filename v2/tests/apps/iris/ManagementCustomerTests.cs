using Shopper.Contracts;
using Shopper.Sync;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

public sealed class ManagementCustomerTests
{
    [Fact]
    public async Task Archive_requires_empty_accounts_and_no_holds_then_remains_searchable_and_restorable()
    {
        await using var database = await Database.EmptyAsync();
        var (_, register) = await DemoRegister.CreateAsync(database);
        var customer = Guid.Parse(await database.OneAsync("SELECT id FROM customer WHERE name='Kofi Asare'"));
        var ownerId = Guid.Parse(await database.OneAsync("SELECT id FROM \"user\" WHERE email='ama@makola.test'"));
        await using var box = await Box.StartAsync(database);
        using var client = new ShopClient(box.Address, new ServerTrust(null));
        var owner = await client.ManageAsync("ama@makola.test", "makola-owner", "");
        async Task<DeskRow> Row() =>
            Assert.Single((await client.DeskAsync("customers", "Kofi Asare", "", 0, owner.Token)).Rows, item =>
                item.Id == customer.ToString()
            );
        var row = await Row();
        Assert.Contains(row.Actions, action => action.Key == "archive");
        async Task Refused(string code)
        {
            var error = await Assert.ThrowsAsync<ServerRefused>(() =>
                client.SubmitAsync(
                    new DeskEdit("customers", "archive", Guid.CreateVersion7(), row.Id, row.Version, new()),
                    owner.Token
                )
            );
            Assert.Equal(code, error.Code);
        }
        await database.RunAsync(
            $"INSERT INTO credit_entry(org_id,customer_id,kind,amount,reason,occurred_at) VALUES ('{register.Scope.OrgId}','{customer}','transfer',50000,'test',now())"
        );
        await Refused("BALANCE_NOT_ZERO");
        await database.RunAsync(
            $"INSERT INTO credit_entry(org_id,customer_id,kind,amount,reason,occurred_at) VALUES ('{register.Scope.OrgId}','{customer}','transfer',-50000,'test',now()); INSERT INTO loyalty_entry(org_id,customer_id,reason,points,occurred_at) VALUES ('{register.Scope.OrgId}','{customer}','transfer',3,now())"
        );
        await Refused("POINTS_NOT_ZERO");
        await database.RunAsync(
            $"INSERT INTO loyalty_entry(org_id,customer_id,reason,points,occurred_at) VALUES ('{register.Scope.OrgId}','{customer}','transfer',-3,now()); INSERT INTO account_hold(org_id,customer_id,kind,amount,branch_id,device_id,cashier_id) VALUES ('{register.Scope.OrgId}','{customer}','credit',10000,'{register.Scope.BranchId}','{register.Scope.DeviceId}','{ownerId}')"
        );
        await Refused("HOLDS_OPEN");
        await database.RunAsync($"UPDATE account_hold SET status='released' WHERE customer_id='{customer}'");
        var archive = new DeskEdit("customers", "archive", Guid.CreateVersion7(), row.Id, row.Version, new());
        await client.SubmitAsync(archive, owner.Token);
        await client.SubmitAsync(archive, owner.Token);
        Assert.Equal("True", await database.OneAsync($"SELECT archived_at IS NOT NULL FROM customer WHERE id='{customer}'"));
        var archived = await Row();
        Assert.Contains(archived.Actions, action => action.Key == "restore");
        Assert.Equal(
            "CONFLICT",
            (
                await Assert.ThrowsAsync<ServerRefused>(() =>
                    client.SubmitAsync(
                        new DeskEdit("customers", "archive", Guid.CreateVersion7(), row.Id, row.Version, new()),
                        owner.Token
                    )
                )
            ).Code
        );
        await client.SubmitAsync(
            new DeskEdit("customers", "restore", Guid.CreateVersion7(), archived.Id, archived.Version, new()),
            owner.Token
        );
        Assert.Equal("True", await database.OneAsync($"SELECT archived_at IS NULL FROM customer WHERE id='{customer}'"));
    }

    [Fact]
    public async Task Merge_transfers_both_ledgers_once_releases_expired_holds_and_expires_kyc()
    {
        await using var database = await Database.EmptyAsync();
        var (_, register) = await DemoRegister.CreateAsync(database);
        var winner = Guid.Parse(await database.OneAsync("SELECT id FROM customer WHERE name='Esi Quaye'"));
        var loser = Guid.Parse(await database.OneAsync("SELECT id FROM customer WHERE name='Kofi Asare'"));
        var ownerId = Guid.Parse(await database.OneAsync("SELECT id FROM \"user\" WHERE email='ama@makola.test'"));
        await database.RunAsync(
            $"""
            INSERT INTO credit_entry(org_id,customer_id,kind,amount,reason,occurred_at) VALUES
              ('{register.Scope.OrgId}','{winner}','transfer',100000,'opening',now()),('{register.Scope.OrgId}','{loser}','transfer',300000,'opening',now());
            INSERT INTO loyalty_entry(org_id,customer_id,reason,points,occurred_at) VALUES
              ('{register.Scope.OrgId}','{winner}','transfer',4,now()),('{register.Scope.OrgId}','{loser}','transfer',7,now());
            INSERT INTO account_hold(org_id,customer_id,kind,amount,branch_id,device_id,cashier_id,created_at)
            VALUES ('{register.Scope.OrgId}','{loser}','credit',10000,'{register.Scope.BranchId}','{register.Scope.DeviceId}','{ownerId}',now()-interval '2 hours'),
              ('{register.Scope.OrgId}','{loser}','credit',10000,'{register.Scope.BranchId}','{register.Scope.DeviceId}','{ownerId}',now());
            INSERT INTO kyc_case(org_id,customer_id,purpose,requested_limit,phone,status,otp_digest,opened_by)
            VALUES ('{register.Scope.OrgId}','{loser}','credit',100000,'0205556677','otp_sent','fixture-digest','{ownerId}');
            """
        );
        await using var box = await Box.StartAsync(database);
        using var client = new ShopClient(box.Address, new ServerTrust(null));
        var owner = await client.ManageAsync("ama@makola.test", "makola-owner", "");
        var row = Assert.Single((await client.DeskAsync("customers", "Kofi Asare", "", 0, owner.Token)).Rows, item =>
            item.Id == loser.ToString()
        );
        Assert.Contains(row.Actions, action => action.Key == "merge");
        DeskEdit Merge(string name) =>
            new(
                "customers",
                "merge",
                Guid.CreateVersion7(),
                row.Id,
                row.Version,
                new() { ["phone"] = "0244111222", ["name"] = name }
            );
        var cashier = await client.ManageAsync("efua@makola.test", "makola-cashier", "");
        await Assert.ThrowsAsync<ServerRefused>(() => client.SubmitAsync(Merge("Esi Quaye"), cashier.Token));
        await database.RunAsync(
            $"INSERT INTO member_branch(org_id,member_id,branch_id) SELECT m.org_id,m.id,'{register.Scope.BranchId}' FROM member m JOIN \"user\" u ON u.id=m.user_id AND u.org_id=m.org_id WHERE u.email='yaw@makola.test'"
        );
        var manager = await client.ManageAsync("yaw@makola.test", "makola-manager", "");
        await Assert.ThrowsAsync<ServerRefused>(() => client.SubmitAsync(Merge("Esi Quaye"), manager.Token));
        await Assert.ThrowsAsync<ServerRefused>(() => client.SubmitAsync(Merge("Wrong name"), owner.Token));
        Assert.Equal(
            "HOLDS_OPEN",
            (await Assert.ThrowsAsync<ServerRefused>(() => client.SubmitAsync(Merge("Esi Quaye"), owner.Token))).Code
        );
        await database.RunAsync($"UPDATE account_hold SET created_at=now()-interval '2 hours' WHERE customer_id='{loser}'");
        var request = Merge("Esi Quaye");
        await client.SubmitAsync(request, owner.Token);
        await client.SubmitAsync(request, owner.Token);
        Assert.Equal(
            "Esi Quaye|Kofi Asare|t|" + winner,
            await database.OneAsync(
                $"SELECT concat_ws('|',w.name,l.name,l.archived_at IS NOT NULL,l.merged_into_id) FROM customer w,customer l WHERE w.id='{winner}' AND l.id='{loser}'"
            )
        );
        Assert.Equal(
            "400000|0",
            await database.OneAsync(
                $"SELECT concat_ws('|',(SELECT sum(amount) FROM credit_entry WHERE customer_id='{winner}'),(SELECT sum(amount) FROM credit_entry WHERE customer_id='{loser}'))"
            )
        );
        Assert.Equal(
            "11|0",
            await database.OneAsync(
                $"SELECT concat_ws('|',(SELECT sum(points) FROM loyalty_entry WHERE customer_id='{winner}'),(SELECT sum(points) FROM loyalty_entry WHERE customer_id='{loser}'))"
            )
        );
        Assert.Equal(
            "2|2",
            await database.OneAsync(
                $"SELECT concat_ws('|',(SELECT count(*) FROM credit_entry WHERE customer_id IN ('{winner}','{loser}') AND kind='transfer')-2,(SELECT count(*) FROM loyalty_entry WHERE customer_id IN ('{winner}','{loser}') AND reason='transfer')-2)"
            )
        );
        Assert.Equal(
            "2",
            await database.OneAsync($"SELECT count(*) FROM account_hold WHERE customer_id='{loser}' AND status='released'")
        );
        Assert.Equal(
            "expired|t",
            await database.OneAsync($"SELECT concat_ws('|',status,otp_digest IS NULL) FROM kyc_case WHERE customer_id='{loser}'")
        );
        Assert.Equal(
            "0",
            await database.OneAsync(
                "SELECT count(*) FROM audit_log WHERE command='management.change' AND payload::text LIKE '%0244111222%'"
            )
        );
        await Until.TrueAsync(
            async () =>
                await database.OneAsync(
                    $"SELECT count(*) FROM workflow_run WHERE org_id='{register.Scope.OrgId}' AND type='customer-account' AND instance_id IN ('{winner}','{loser}')"
                ) == "2",
            () => box.Log
        );
    }
}
