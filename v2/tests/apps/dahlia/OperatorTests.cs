using System.Net;
using NSec.Cryptography;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

public sealed class OperatorTests
{
    [Fact]
    public async Task Only_a_platform_reviewer_can_decide_the_version_seen_and_both_chains_record_it()
    {
        await using var db = await Database.EmptyAsync();
        await DemoRegister.CreateAsync(db);
        var platform = await db.OneAsync("SELECT id FROM org");
        await using var box = await Box.StartHostAsync(db, "dahlia");
        await box.KillAsync();
        box.Settings["SHOPPER_PLATFORM_ORG"] = platform;
        await box.StartAsync();
        using var owner = new Browser(box.Address);
        await owner.PostAsync(
            "/sign-in",
            new
            {
                shopCode = "makola",
                email = "ama@makola.test",
                password = "makola-owner",
            }
        );
        Assert.Equal(HttpStatusCode.Forbidden, await owner.StatusAsync("/platform"));
        using var guest = new Browser(box.Address);
        Assert.Equal(HttpStatusCode.Found, await guest.StatusAsync("/platform/tenants/ansa"));
        await SeedAsync(db);
        var page = await owner.ReadAsync("/platform");
        Assert.Contains("Ansa Foods", page);
        Assert.DoesNotContain("22001234567", page);
        const string tenant = "/platform/tenants/ansa";
        var file = await owner.ReadAsync(tenant);
        Assert.Contains("R-136", file);
        Assert.DoesNotContain("22001234567", file);
        await owner.PostAsync(tenant + "/channel", new { channel = "pilot" });
        Assert.Equal("pilot", await db.OneAsync("SELECT update_channel FROM org WHERE slug='ansa'"));
        await owner.PostAsync(tenant + "/decision", new { version = 1, decision = "approved" });
        await owner.PostAsync(tenant + "/decision", new { version = 2, decision = "rejected" });
        Assert.Equal("in_review", await db.OneAsync("SELECT status FROM kyb_case"));
        var decision = new
        {
            version = 2,
            decision = "rejected",
            note = "The registration number is incomplete.",
        };
        await owner.PostAsync(tenant + "/decision", decision);
        await owner.PostAsync(tenant + "/decision", new { version = 2, decision = "approved" });
        Assert.Equal("rejected", await db.OneAsync("SELECT status FROM kyb_case"));
        Assert.Equal(
            "1",
            await db.OneAsync(
                $"SELECT count(*) FROM audit_log WHERE org_id='{platform}' AND command='platform.kyb.decide' AND actor_id IS NOT NULL"
            )
        );
        Assert.Equal(
            "1",
            await db.OneAsync(
                $"SELECT count(*) FROM audit_log WHERE org_id<>'{platform}' AND command='kyb.decide' AND actor_id IS NULL"
            )
        );
        await db.RunAsync(
            "DELETE FROM role_permission WHERE permission_id IN (SELECT id FROM permission WHERE code='platform.kyb.review')"
        );
        Assert.DoesNotContain("R-136", await owner.ReadAsync(tenant));
        await db.RunAsync("UPDATE kyb_case SET status='in_review',decided_at=null,version=3");
        await owner.PostAsync(tenant + "/decision", new { version = 3, decision = "approved" });
        Assert.Equal("in_review", await db.OneAsync("SELECT status FROM kyb_case"));
        await box.KillAsync();
        box.Settings["SHOPPER_PLATFORM_ORG"] = await db.OneAsync("SELECT id FROM org WHERE slug='ansa'");
        await box.StartAsync();
        Assert.Equal(HttpStatusCode.Forbidden, await owner.StatusAsync("/platform"));
    }

    [Fact]
    public async Task An_operator_can_pause_resume_and_revoke_a_relay_but_cannot_resume_a_revoked_one()
    {
        await using var db = await Database.EmptyAsync();
        await DemoRegister.CreateAsync(db);
        await using var box = await Box.StartHostAsync(db, "dahlia");
        await box.KillAsync();
        box.Settings["SHOPPER_PLATFORM_ORG"] = await db.OneAsync("SELECT id FROM org");
        await SeedAsync(db);
        using var issuer = new Key(
            SignatureAlgorithm.Ed25519,
            new KeyCreationParameters { ExportPolicy = KeyExportPolicies.AllowPlaintextExport }
        );
        LicenceTests.SetKey(box, issuer);
        await SeedBoxAsync(db);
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
        var licence = await db.OneAsync("SELECT licence_id FROM licence_purchase WHERE kind='licence'");
        const string path = "/platform/tenants/ansa/relay";
        await user.PostAsync(path, new { licence, action = "enrol" });
        await user.PostAsync(path, new { licence, action = "pause" });
        Assert.Equal("false", await db.OneAsync("SELECT online_orders::text FROM relay_box"));
        await user.PostAsync(path, new { licence, action = "resume" });
        Assert.Equal("true", await db.OneAsync("SELECT online_orders::text FROM relay_box"));
        await user.PostAsync(path, new { licence, action = "revoke" });
        await user.PostAsync(path, new { licence, action = "resume" });
        Assert.Equal("1", await db.OneAsync("SELECT count(*) FROM relay_box WHERE NOT online_orders AND revoked_at IS NOT NULL"));
        var move = new
        {
            licence,
            action = "move",
            request = LicenceTests.Code("b"),
        };
        await user.PostAsync(path, move);
        Assert.Equal("1", await db.OneAsync("SELECT count(*) FROM licence_revocation WHERE revoked_at IS NOT NULL"));
        var next = await db.OneAsync("SELECT replaced_by FROM licence_revocation");
        Assert.NotEqual(licence, next);
        Assert.Equal(next, await db.OneAsync("SELECT licence_id FROM licence_purchase WHERE machine = repeat('b',64)"));
        Assert.Equal(next, await db.OneAsync("SELECT renews_licence_id FROM licence_purchase WHERE kind='renewal'"));
        Assert.Contains("replacement box", await user.PostAsync(path, move));
        Assert.Equal(
            "2",
            await db.OneAsync("SELECT count(*) FROM audit_log WHERE command IN ('relay.move','platform.relay.move')")
        );
    }

    internal static Task SeedBoxAsync(Database db) =>
        db.RunAsync(
            """
            INSERT INTO licence_purchase (org_id,reference,amount,terminals,maintenance_months,checkout_url,licence_id,
              machine,licence,status,paid_at)
            SELECT id,'paid-box',1000000,5,12,'',uuidv7(),repeat('a',64),
              jsonb_build_object('site',name,'maintenanceUntil',current_date+90),'paid',now()
              FROM org WHERE slug='ansa';
            INSERT INTO licence_purchase (org_id,reference,amount,terminals,maintenance_months,checkout_url,
              kind,renews_licence_id,renews_until)
            SELECT org_id,'renew-box',100000,5,12,'','renewal',licence_id,current_date+455
            FROM licence_purchase WHERE reference='paid-box';
            """
        );

    internal static Task SeedAsync(Database db) =>
        db.RunAsync(
            """
            INSERT INTO permission (org_id,code,till_allowed)
            SELECT id,unnest(ARRAY['platform.tenant.read','platform.tenant.update','platform.kyb.review']),false FROM org;
            INSERT INTO role_permission (org_id,role_id,permission_id)
            SELECT r.org_id,r.id,p.id FROM role r JOIN permission p ON p.org_id=r.org_id
              WHERE r.protected_owner AND p.code LIKE 'platform.%';
            INSERT INTO org(name,slug,mode) VALUES ('Ansa Foods','ansa','relay');
            INSERT INTO kyb_case(org_id,business_name,status,version,registration_number,settlement_account,checks)
            SELECT id,name,'in_review',2,'R-136','22001234567','[{"check":"documents","ok":true}]' FROM org WHERE slug='ansa';
            """
        );
}
