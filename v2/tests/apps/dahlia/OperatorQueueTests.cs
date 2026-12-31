using System.Net;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

public sealed class OperatorQueueTests
{
    [Fact]
    public async Task Staff_can_find_older_shops_and_only_reviewers_can_filter_submissions()
    {
        await using var db = await Database.EmptyAsync();
        await DemoRegister.CreateAsync(db);
        await using var box = await Box.StartHostAsync(db, "dahlia");
        await box.KillAsync();
        box.Settings["SHOPPER_PLATFORM_ORG"] = await db.OneAsync("SELECT id FROM org");
        await OperatorTests.SeedAsync(db);
        await db.RunAsync(
            """
            INSERT INTO org(name,slug,mode,created_at)
            SELECT 'Shop '||n,'shop-'||n,'full',now()-n*interval '1 hour' FROM generate_series(1,102) n;
            INSERT INTO relay_box (org_id,licence_id,machine,site,publish_lag_ms,online_orders)
            SELECT id,uuidv7(),repeat('a',64),'Tema West',5200,true FROM org WHERE slug='ansa';
            INSERT INTO kyb_case(org_id,business_name,status,version,submitted_at)
            SELECT id,'Capital Stores','in_review',1,now()-interval '1 day' FROM org WHERE slug='shop-102';
            UPDATE kyb_case SET submitted_at=now() WHERE version=2;
            INSERT INTO kyb_case(org_id,business_name,status,version)
            SELECT id,'Failed checks','checks_failed',1 FROM org WHERE slug='shop-101';
            """
        );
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
        Assert.DoesNotContain("Shop 102", await user.ReadAsync("/platform"));
        Assert.Contains("Shop 102", await user.ReadAsync("/platform?q=shop&page=3"));
        var reviews = await user.ReadAsync("/platform?view=in_review");
        Assert.Contains("Capital Stores", reviews);
        Assert.DoesNotContain("Shop 101", reviews);
        Assert.True(
            reviews.IndexOf("Capital Stores", StringComparison.Ordinal) < reviews.IndexOf("Ansa Foods", StringComparison.Ordinal)
        );
        var relays = await user.ReadAsync("/platform?view=relays");
        Assert.Contains("Tema West", relays);
        Assert.Contains("5200", relays);
        Assert.DoesNotContain("Shop 102", relays);
        Assert.DoesNotContain(new string('a', 64), relays);
        Assert.Contains("Failed checks", await user.ReadAsync("/platform?view=checks_failed"));
        await db.RunAsync(
            "DELETE FROM role_permission WHERE permission_id IN (SELECT id FROM permission WHERE code='platform.tenant.read')"
        );
        Assert.Equal(HttpStatusCode.Forbidden, await user.StatusAsync("/platform?view=relays"));
        Assert.Contains("Failed checks", await user.ReadAsync("/platform/tenants/shop-101"));
        Assert.Equal(HttpStatusCode.NotFound, await user.StatusAsync("/platform/tenants/shop-100"));
    }
}
