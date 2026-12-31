using Shopper.Application.Verification;
using Shopper.Contracts;
using Shopper.Persistence.Commands;
using Shopper.Sync;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

public sealed class ManagementIdentityWorkflowTests
{
    [Fact]
    public async Task Decision_wakes_the_real_waiting_identity_workflow()
    {
        await using var db = await Database.EmptyAsync();
        var (_, register) = await DemoRegister.CreateAsync(db);
        var org = register.Scope.OrgId;
        var customer = await db.OneAsync("SELECT id FROM customer WHERE name='Kofi Asare'");
        var owner = await db.OneAsync("SELECT id FROM \"user\" WHERE email='ama@makola.test'");
        var id = Guid.CreateVersion7();
        await db.RunAsync(
            $"INSERT INTO kyc_case(id,org_id,customer_id,purpose,requested_limit,phone,status,opened_by,decision_due_at,full_name) VALUES ('{id}','{org}','{customer}','credit',500000,'0205556677','review','{owner}',now()+interval '7 days','Kofi Asare')"
        );
        using var provider = new FakePaystack();
        await using var worker = await MomoWorker.StartAsync(db, provider);
        await worker.Get<KycFlow>().StartAsync(new CommandContext(org, "test"), id, default);
        await Until.TrueAsync(async () =>
            await db.OneAsync(
                $"SELECT count(*) FROM workflow_run WHERE instance_id='{id}' AND type='kyc' AND engine='runwick' AND status='waiting'"
            ) == "1"
        );
        await using var box = await Box.StartAsync(db);
        using var client = new ShopClient(box.Address, new ServerTrust(null));
        var login = await client.ManageAsync("ama@makola.test", "makola-owner", "");
        var row = Assert.Single((await client.DeskAsync("kyc", "Kofi", "", 0, login.Token)).Rows, r => r.Id == id.ToString());
        await client.SubmitAsync(
            new DeskEdit("kyc", "reject", Guid.CreateVersion7(), row.Id, row.Version, new() { ["note"] = "Unable to verify" }),
            login.Token
        );
        await Until.TrueAsync(
            async () =>
                await db.OneAsync($"SELECT status FROM workflow_run WHERE instance_id='{id}' AND type='kyc'") == "completed",
            () => box.Log,
            seconds: 60
        );
        Assert.Equal(
            "rejected",
            await db.OneAsync($"SELECT current_step FROM workflow_run WHERE instance_id='{id}' AND type='kyc'")
        );
        Assert.Equal("1", await db.OneAsync($"SELECT count(*) FROM audit_log WHERE entity_id='{id}' AND command='kyc.close'"));
    }
}
