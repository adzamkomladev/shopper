using Shopper.Contracts;
using Shopper.Sync;

namespace Shopper.Tests.BoxProcess;

public sealed partial class ManagementIdentityCaptureTests
{
    [Fact]
    public async Task Case_workers_only_see_their_purpose_and_cannot_decide_without_approval()
    {
        var owner = await _db.OneAsync("SELECT id FROM \"user\" WHERE email='ama@makola.test'");
        var manager = await _db.OneAsync("SELECT id FROM \"user\" WHERE email='yaw@makola.test'");
        var role = await _db.OneAsync("SELECT id FROM role WHERE name='admin'");
        var roleWorker = Guid.CreateVersion7();
        var creditWorker = Guid.CreateVersion7();
        var creditCase = Guid.CreateVersion7();
        var roleCase = Guid.CreateVersion7();
        await _db.RunAsync(
            $"""
            INSERT INTO role(id,org_id,name) VALUES ('{roleWorker}','{_org}','Role checker'),('{creditWorker}','{_org}','Credit checker');
            INSERT INTO role_permission(org_id,role_id,permission_id)
              SELECT org_id,'{roleWorker}',id FROM permission WHERE org_id='{_org}' AND code='role.write';
            INSERT INTO role_permission(org_id,role_id,permission_id)
              SELECT org_id,'{creditWorker}',id FROM permission WHERE org_id='{_org}' AND code='customer.manage';
            UPDATE member SET role_id='{roleWorker}' WHERE org_id='{_org}' AND user_id='{_staff}';
            UPDATE member SET role_id='{creditWorker}' WHERE org_id='{_org}' AND user_id='{manager}';
            INSERT INTO kyc_case(id,org_id,customer_id,purpose,requested_limit,phone,status,opened_by,decision_due_at,full_name)
              VALUES ('{creditCase}','{_org}','{_customer}','credit',420000,'0205556677','review','{owner}',now()+interval '7 days','Kofi Asare');
            INSERT INTO kyc_case(id,org_id,member_id,purpose,requested_role_id,phone,status,opened_by,decision_due_at,full_name)
              VALUES ('{roleCase}','{_org}','{_staff}','role','{role}','0205556677','review','{owner}',now()+interval '7 days','Efua Mensah');
            """
        );
        var roleLogin = await _client.ManageAsync("efua@makola.test", "makola-cashier", "makola");
        var creditLogin = await _client.ManageAsync("yaw@makola.test", "makola-manager", "makola");
        var roles = await _client.DeskAsync("kyc", "", "", 0, roleLogin.Token);
        var credits = await _client.DeskAsync("kyc", "", "", 0, creditLogin.Token);
        Assert.Contains(roles.Rows, row => row.Id == roleCase.ToString());
        Assert.DoesNotContain(roles.Rows, row => row.Id == creditCase.ToString());
        Assert.Contains(credits.Rows, row => row.Id == creditCase.ToString());
        Assert.DoesNotContain(credits.Rows, row => row.Id == roleCase.ToString());
        var row = Assert.Single(credits.Rows, item => item.Id == creditCase.ToString());
        await Assert.ThrowsAsync<ServerRefused>(() =>
            _client.SubmitAsync(
                new DeskEdit(
                    "kyc",
                    "approve",
                    Guid.CreateVersion7(),
                    row.Id,
                    row.Version,
                    new() { ["note"] = "Verified", ["limit"] = "42.00" }
                ),
                creditLogin.Token
            )
        );
        Assert.Equal("review", await _db.OneAsync($"SELECT status FROM kyc_case WHERE id='{creditCase}'"));
    }
}
