using Shopper.Contracts;
using Shopper.Sync;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

public sealed class ManagementIdentityTests
{
    [Fact]
    public async Task Credit_review_requires_sighted_document_and_records_one_verified_decision()
    {
        await using var db = await Database.EmptyAsync();
        var (_, register) = await DemoRegister.CreateAsync(db);
        var org = register.Scope.OrgId;
        var customer = await db.OneAsync("SELECT id FROM customer WHERE name='Kofi Asare'");
        var ownerId = await db.OneAsync("SELECT id FROM \"user\" WHERE email='ama@makola.test'");
        var id = Guid.CreateVersion7();
        await db.RunAsync(
            $"""
            INSERT INTO kyc_case(id,org_id,customer_id,purpose,requested_limit,phone,status,opened_by,decision_due_at,id_type,id_fingerprint,id_masked,full_name)
            VALUES ('{id}','{org}','{customer}','credit',500000,'0205556677','review','{ownerId}',now()+interval '7 days','ghana_card',repeat('a',64),'GHA-•••••••89-0','Kofi Asare')
            """
        );
        await using var box = await Box.StartAsync(db);
        using var client = new ShopClient(box.Address, new ServerTrust(null));
        var owner = await client.ManageAsync("ama@makola.test", "makola-owner", "");
        var row = Assert.Single((await client.DeskAsync("kyc", "Kofi", "", 0, owner.Token)).Rows, r => r.Id == id.ToString());
        Assert.NotEmpty(row.Version);
        Assert.Contains("Kofi Asare", row.Title);
        Assert.Contains("89-0", row.Detail);
        var action = Assert.Single(row.Actions, a => a.Key == "approve");
        Assert.Equal("no", Assert.Single(action.Fields, f => f.Key == "sighted").Value);
        DeskEdit Approve(string note, string sighted, string limit) =>
            new(
                "kyc",
                "approve",
                Guid.CreateVersion7(),
                row.Id,
                row.Version,
                new()
                {
                    ["note"] = note,
                    ["sighted"] = sighted,
                    ["limit"] = limit,
                }
            );
        await Assert.ThrowsAsync<ServerRefused>(() => client.SubmitAsync(Approve("Viewed", "no", "42.00"), owner.Token));
        await Assert.ThrowsAsync<ServerRefused>(() => client.SubmitAsync(Approve("", "yes", "42.00"), owner.Token));
        await Assert.ThrowsAsync<ServerRefused>(() => client.SubmitAsync(Approve("Viewed", "yes", "0"), owner.Token));
        Assert.Equal("review", await db.OneAsync($"SELECT status FROM kyc_case WHERE id='{id}'"));
        var edit = Approve("ID viewed", "yes", "42.00");
        await client.SubmitAsync(edit, owner.Token);
        await client.SubmitAsync(edit, owner.Token);
        Assert.Equal(
            "approved|420000|true|ID viewed|" + ownerId,
            await db.OneAsync(
                $"SELECT status||'|'||approved_limit||'|'||id_sighted||'|'||decision_note||'|'||decided_by FROM kyc_case WHERE id='{id}'"
            )
        );
        Assert.Equal(
            "420000|true",
            await db.OneAsync($"SELECT credit_limit||'|'||(kyc_verified_at IS NOT NULL) FROM customer WHERE id='{customer}'")
        );
        Assert.Equal("1", await db.OneAsync($"SELECT count(*) FROM audit_log WHERE entity_id='{id}' AND command='kyc.decide'"));
        Assert.Equal(
            "0",
            await db.OneAsync(
                $"SELECT count(*) FROM audit_log WHERE entity_id='{id}' AND (payload::text LIKE '%0205556677%' OR payload::text LIKE '%'||repeat('a',64)||'%')"
            )
        );
        await Assert.ThrowsAsync<ServerRefused>(() => client.SubmitAsync(Approve("Old draft", "yes", "41.00"), owner.Token));
    }

    [Fact]
    public async Task Rejection_requires_reason_and_does_not_change_customer_credit()
    {
        await using var db = await Database.EmptyAsync();
        var (_, register) = await DemoRegister.CreateAsync(db);
        var customer = await db.OneAsync("SELECT id FROM customer WHERE name='Kofi Asare'");
        var ownerId = await db.OneAsync("SELECT id FROM \"user\" WHERE email='ama@makola.test'");
        var id = Guid.CreateVersion7();
        await db.RunAsync(
            $"INSERT INTO kyc_case(id,org_id,customer_id,purpose,requested_limit,phone,status,opened_by,decision_due_at,full_name) VALUES ('{id}','{register.Scope.OrgId}','{customer}','credit',500000,'0205556677','review','{ownerId}',now()+interval '7 days','Kofi Asare')"
        );
        await using var box = await Box.StartAsync(db);
        using var client = new ShopClient(box.Address, new ServerTrust(null));
        var owner = await client.ManageAsync("ama@makola.test", "makola-owner", "");
        var row = Assert.Single((await client.DeskAsync("kyc", "Kofi", "", 0, owner.Token)).Rows, r => r.Id == id.ToString());
        Assert.Contains(row.Actions, a => a.Key == "reject");
        DeskEdit Reject(string note) =>
            new("kyc", "reject", Guid.CreateVersion7(), row.Id, row.Version, new() { ["note"] = note });
        await Assert.ThrowsAsync<ServerRefused>(() => client.SubmitAsync(Reject(""), owner.Token));
        var edit = Reject("Could not verify");
        await client.SubmitAsync(edit, owner.Token);
        await client.SubmitAsync(edit, owner.Token);
        Assert.Equal(
            "rejected|Could not verify|" + ownerId,
            await db.OneAsync($"SELECT status||'|'||decision_note||'|'||decided_by FROM kyc_case WHERE id='{id}'")
        );
        Assert.Equal(
            "0|true",
            await db.OneAsync($"SELECT credit_limit||'|'||(kyc_verified_at IS NULL) FROM customer WHERE id='{customer}'")
        );
    }

    [Fact]
    public async Task Role_review_requires_shop_wide_authority_and_cannot_grant_owner()
    {
        await using var db = await Database.EmptyAsync();
        var (_, register) = await DemoRegister.CreateAsync(db);
        var org = register.Scope.OrgId;
        var ownerId = await db.OneAsync("SELECT id FROM \"user\" WHERE email='ama@makola.test'");
        var target = await db.OneAsync("SELECT id FROM \"user\" WHERE email='efua@makola.test'");
        var admin = await db.OneAsync("SELECT id FROM role WHERE name='admin'");
        var protectedRole = await db.OneAsync("SELECT id FROM role WHERE protected_owner");
        var id = Guid.CreateVersion7();
        await db.RunAsync(
            $"INSERT INTO kyc_case(id,org_id,member_id,purpose,requested_role_id,phone,status,opened_by,decision_due_at,full_name) VALUES ('{id}','{org}','{target}','role','{admin}','0205556677','review','{ownerId}',now()+interval '7 days','Efua Mensah')"
        );
        await using var box = await Box.StartAsync(db);
        using var client = new ShopClient(box.Address, new ServerTrust(null));
        var manager = await client.ManageAsync("yaw@makola.test", "makola-manager", "");
        var cashier = await client.ManageAsync("efua@makola.test", "makola-cashier", "");
        var row = Assert.Single((await client.DeskAsync("kyc", "Efua", "", 0, manager.Token)).Rows, r => r.Id == id.ToString());
        DeskEdit Approve(string role) =>
            new("kyc", "approve", Guid.CreateVersion7(), row.Id, row.Version, new() { ["note"] = "Verified", ["role"] = role });
        await Assert.ThrowsAsync<ServerRefused>(() => client.DeskAsync("kyc", "", "", 0, cashier.Token));
        await Assert.ThrowsAsync<ServerRefused>(() => client.SubmitAsync(Approve(admin), cashier.Token));
        await Assert.ThrowsAsync<ServerRefused>(() => client.SubmitAsync(Approve(protectedRole), manager.Token));
        await db.RunAsync(
            $"INSERT INTO member_branch(org_id,member_id,branch_id) SELECT m.org_id,m.id,'{register.Scope.BranchId}' FROM member m JOIN \"user\" u ON u.id=m.user_id WHERE u.email='yaw@makola.test'"
        );
        var limited = await client.ManageAsync("yaw@makola.test", "makola-manager", "");
        await Assert.ThrowsAsync<ServerRefused>(() => client.DeskAsync("kyc", "", "", 0, limited.Token));
        await Assert.ThrowsAsync<ServerRefused>(() => client.SubmitAsync(Approve(admin), limited.Token));
        await db.RunAsync(
            $"DELETE FROM member_branch WHERE org_id='{org}' AND member_id=(SELECT m.id FROM member m JOIN \"user\" u ON u.id=m.user_id WHERE u.email='yaw@makola.test')"
        );
        manager = await client.ManageAsync("yaw@makola.test", "makola-manager", "");
        await client.SubmitAsync(Approve(admin), manager.Token);
        Assert.Equal(
            "approved|" + admin,
            await db.OneAsync($"SELECT status||'|'||approved_role_id FROM kyc_case WHERE id='{id}'")
        );
        Assert.Equal(admin, await db.OneAsync($"SELECT role_id FROM member WHERE user_id='{target}'"));
    }

    [Theory]
    [InlineData("expired")]
    [InlineData("otp_sent")]
    [InlineData("legacy")]
    public async Task Decisions_cannot_bypass_review_deadline_step_or_legacy_owner(string condition)
    {
        await using var db = await Database.EmptyAsync();
        var (_, register) = await DemoRegister.CreateAsync(db);
        var customer = await db.OneAsync("SELECT id FROM customer WHERE name='Kofi Asare'");
        var ownerId = await db.OneAsync("SELECT id FROM \"user\" WHERE email='ama@makola.test'");
        var id = Guid.CreateVersion7();
        var status = condition == "otp_sent" ? "otp_sent" : "review";
        var deadline = condition == "expired" ? "now()-interval '1 day'" : "now()+interval '7 days'";
        await db.RunAsync(
            $"INSERT INTO kyc_case(id,org_id,customer_id,purpose,requested_limit,phone,status,opened_by,decision_due_at,full_name) VALUES ('{id}','{register.Scope.OrgId}','{customer}','credit',500000,'0205556677','{status}','{ownerId}',{deadline},'Kofi Asare')"
        );
        if (condition == "legacy")
            await db.RunAsync(
                $"INSERT INTO workflow_run(org_id,instance_id,business_key,type,current_step,status) VALUES ('{register.Scope.OrgId}','{id}','{id}','kyc','review','waiting')"
            );
        await using var box = await Box.StartAsync(db);
        using var client = new ShopClient(box.Address, new ServerTrust(null));
        var owner = await client.ManageAsync("ama@makola.test", "makola-owner", "");
        var row = Assert.Single((await client.DeskAsync("kyc", "Kofi", "", 0, owner.Token)).Rows, r => r.Id == id.ToString());
        await Assert.ThrowsAsync<ServerRefused>(() =>
            client.SubmitAsync(
                new DeskEdit(
                    "kyc",
                    "approve",
                    Guid.CreateVersion7(),
                    row.Id,
                    row.Version,
                    new()
                    {
                        ["note"] = "Verified",
                        ["sighted"] = "yes",
                        ["limit"] = "42.00",
                    }
                ),
                owner.Token
            )
        );
        Assert.NotEqual("approved", await db.OneAsync($"SELECT status FROM kyc_case WHERE id='{id}'"));
        Assert.Equal("0", await db.OneAsync($"SELECT credit_limit FROM customer WHERE id='{customer}'"));
    }
}
