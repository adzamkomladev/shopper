using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

public sealed class OperatorHistoryTests
{
    [Fact]
    public async Task Support_can_diagnose_one_shop_without_giving_its_history_to_a_verification_reviewer()
    {
        await using var db = await Database.EmptyAsync();
        await DemoRegister.CreateAsync(db);
        await using var box = await Box.StartHostAsync(db, "dahlia");
        await box.KillAsync();
        box.Settings["SHOPPER_PLATFORM_ORG"] = await db.OneAsync("SELECT id FROM org");
        await OperatorTests.SeedAsync(db);
        await SeedAsync(db);
        await box.StartAsync();
        using var user = new Browser(box.Address);
        await user.PostAsync(
            "/sign-in",
            new
            {
                shopCode = "makola",
                email = "ama@makola.test",
                password = "makola-owner",
            }
        );
        const string url = "/platform/tenants/ansa";
        await user.PostAsync(url + "/channel", new { channel = "pilot" });
        var file = await user.ReadAsync(url);
        string[] records =
        [
            "Circle branch",
            "Station 8",
            "Orange jam",
            "private@ansa.test",
            "invite@ansa.test",
            "Wait for pickup",
            "INV-2912",
            "tenant.channel",
        ];
        Assert.All(records, record => Assert.Contains(record, file));
        Assert.DoesNotContain("platform.tenant.channel", file);
        Assert.DoesNotContain("Milo tin", file);
        Assert.DoesNotContain("reviewerId", file);
        Assert.DoesNotContain("private-checkout", file);
        Assert.DoesNotContain("never-share", file);
        await db.RunAsync(
            "DELETE FROM role_permission WHERE permission_id IN (SELECT id FROM permission WHERE code='platform.tenant.read')"
        );
        var review = await user.ReadAsync(url);
        Assert.Contains("R-136", review);
        Assert.All(records, record => Assert.DoesNotContain(record, review));
    }

    internal static Task SeedAsync(Database db) =>
        db.RunAsync(
            """
            UPDATE org SET mode='full' WHERE slug='ansa';
            INSERT INTO store(org_id,name) SELECT id,'Circle store' FROM org WHERE slug='ansa';
            INSERT INTO branch(org_id,store_id,name,code) SELECT org_id,id,'Circle branch','CC' FROM store WHERE name='Circle store';
            INSERT INTO device(org_id,branch_id,name,code) SELECT org_id,id,'Station 8','08' FROM branch WHERE name='Circle branch';
            INSERT INTO tax_class(org_id,name,code) SELECT id,'Zero','zero-rated' FROM org WHERE slug='ansa';
            INSERT INTO product(org_id,name,sku,tax_class_id,base_unit)
            SELECT t.org_id,'Orange jam','OJ-8',t.id,'each' FROM tax_class t JOIN org o ON o.id=t.org_id WHERE o.slug='ansa';
            INSERT INTO role(org_id,name,protected_owner) SELECT id,'Owner',true FROM org WHERE slug='ansa';
            INSERT INTO "user"(org_id,email,name) SELECT id,'private@ansa.test','Esi' FROM org WHERE slug='ansa';
            INSERT INTO member(org_id,organization_id,user_id,role_id)
            SELECT u.org_id,u.org_id,u.id,r.id FROM "user" u JOIN role r ON r.org_id=u.org_id WHERE email='private@ansa.test';
            INSERT INTO invitation(org_id,organization_id,email,expires_at,inviter_id,token_digest)
            SELECT org_id,org_id,'invite@ansa.test',now()+interval '1 day',id,'never-share' FROM "user" WHERE email='private@ansa.test';
            INSERT INTO workflow_run(org_id,instance_id,business_key,type,status,current_step)
            SELECT id,'test-pickup','test-pickup','order','waiting','Wait for pickup' FROM org WHERE slug='ansa';
            INSERT INTO subscription(org_id,billing_day,next_invoice_on) SELECT id,5,current_date+30 FROM org WHERE slug='ansa';
            INSERT INTO invoice(org_id,reference,period_start,period_end,stores,terminals,amount,vat,checkout_url)
            SELECT id,'INV-2912',current_date,current_date+30,1,1,120000,20000,'https://private-checkout' FROM org WHERE slug='ansa';
            """
        );
}
