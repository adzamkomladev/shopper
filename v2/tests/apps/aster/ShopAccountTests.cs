using System.Net;
using Shopper.Application.Checkout;
using Shopper.Application.Setup;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

public sealed class ShopAccountTests
{
    internal static void Texts(Box box, FakePaystack sms)
    {
        box.Settings["SHOPPER_SMS_ADDRESS"] = sms.Address.ToString();
        box.Settings["SHOPPER_SMS_KEY"] = FakePaystack.Key;
        box.Settings["SHOPPER_SMS_FROM"] = "Shopper";
        sms.Answers[Send] = () => (200, """{"status":"success"}""");
    }

    internal const string Send = "/api/v2/sms/send";
    private const string Root = "/shop/makola";

    [Fact]
    public async Task Starting_or_resending_to_many_different_numbers_stops_at_the_shops_hourly_limit()
    {
        await using var db = await Database.EmptyAsync();
        var counter = await WebCounter.OpenAsync(db);
        await new DemoStorefront(new Shop(db).Commands).OpenAsync(new(counter.Cashier.OrgId, "test"), default);
        using var sms = new FakePaystack();
        await using var box = await Box.StartAsync(db);
        Texts(box, sms);
        await SignupTests.EnableAsync(box, sms);
        await db.RunAsync(
            """
            INSERT INTO shop_login(org_id,phone,expires_at,sends)
            SELECT id,'024'||lpad(n::text,7,'0'),now()+interval '10 minutes',2
            FROM org CROSS JOIN generate_series(1,50) n
            """
        );
        var id = await db.OneAsync("SELECT id FROM shop_login LIMIT 1");
        await using var aster = await box.StartSiblingAsync("aster");
        using var guest = new Browser(aster.Address);
        var refused = await guest.PostAsync($"{Root}/signin", new { phone = "0241234567" });
        Assert.Contains("This shop has sent too many codes", refused);
        Assert.Contains("This shop has sent too many codes", await guest.PostAsync($"{Root}/signin/{id}/resend", new { }));
        Assert.Equal("100", await db.OneAsync("SELECT sum(sends) FROM shop_login"));
        await db.RunAsync("UPDATE shop_login SET created_at=now()-interval '61 minutes', updated_at=now()-interval '61 minutes'");
        await guest.PostAsync($"{Root}/signin", new { phone = "0241234567" });
        Assert.Equal("101", await db.OneAsync("SELECT sum(sends) FROM shop_login"));
    }

    [Fact]
    public async Task Verified_phone_can_read_its_receipts_and_points_but_does_not_get_staff_or_other_phones_data()
    {
        await using var db = await Database.EmptyAsync();
        var counter = await WebCounter.OpenAsync(db);
        await new DemoStorefront(new Shop(db).Commands).OpenAsync(new(counter.Cashier.OrgId, "test"), default);
        await counter.ScanAsync(WebCounter.Milo);
        var other = await counter.PayAsync(new Payment("cash", 700000));
        await counter.CustomerAsync(points: 200);
        await counter.ScanAsync(WebCounter.Milo);
        var mine = await counter.PayAsync(new Payment("cash", 700000));
        using var sms = new FakePaystack();
        await using var box = await Box.StartAsync(db);
        Texts(box, sms);
        await SignupTests.EnableAsync(box, sms);
        await using var aster = await box.StartSiblingAsync("aster");
        using var guest = new Browser(aster.Address);
        using var stranger = new Browser(aster.Address);
        var receipt = $"{Root}/receipts/{mine}";
        Assert.Equal(HttpStatusCode.NotFound, await guest.StatusAsync(receipt));
        await guest.PostAsync($"{Root}/signin", new { phone = "0241234567" });
        await Until.TrueAsync(() => Task.FromResult(sms.Asked.Any(a => a.Path == Send)), () => box.Log, 8);
        var message = sms.Asked.First(a => a.Path == Send).Body!;
        Assert.Equal("233241234567", (string?)message["recipients"]![0]);
        var login = await db.OneAsync("SELECT id FROM shop_login");
        var path = $"{Root}/signin/{login}";
        await guest.PostAsync($"{path}/resend", new { });
        await Until.TrueAsync(() => Task.FromResult(sms.Asked.Count(a => a.Path == Send) == 2));
        var code = ((string)sms.Asked.Last(a => a.Path == Send).Body!["message"]!)[..6];
        var account = await guest.PostAsync($"{path}/verify", new { code });
        Assert.Contains(mine.ToString()!, account);
        Assert.DoesNotContain(other.ToString()!, account);
        Assert.DoesNotContain("ama@makola.test", account);
        Assert.Contains("\"points\":200", account);
        Assert.Contains("Milo tin", await guest.ReadAsync(receipt));
        Assert.StartsWith("%PDF", await guest.ReadAsync($"{receipt}/pdf"));
        Assert.Equal(HttpStatusCode.NotFound, await guest.StatusAsync($"{Root}/receipts/{other}/pdf"));
        await stranger.PostAsync($"{path}/verify", new { code });
        Assert.Equal(HttpStatusCode.NotFound, await stranger.StatusAsync(receipt));
        Assert.Equal("1", await db.OneAsync("SELECT count(*) FROM shop_session"));
        Assert.Equal(HttpStatusCode.Redirect, await guest.StatusAsync(new Uri(box.Address, "/products").ToString()));
        await guest.PostAsync($"{Root}/account", new { name = "Esi Mensah", email = "esi@shop.test" });
        var home = new
        {
            label = "Home",
            line1 = "22 Palm Road",
            area = "Osu",
            city = "Accra",
            phone = "0241234567",
            isDefault = true,
        };
        await guest.PostAsync($"{Root}/account/addresses", home);
        var first = await db.OneAsync("SELECT id FROM shop_address");
        var second = await guest.PostAsync($"{Root}/account/addresses", home with { label = "Work", line1 = "50 Oxford Road" });
        Assert.Contains("Esi Mensah", second);
        Assert.Contains("50 Oxford Road", second);
        Assert.Equal("Work", await db.OneAsync("SELECT label FROM shop_address WHERE is_default"));
        await stranger.PostAsync($"{Root}/account/addresses/{first}/remove", new { });
        Assert.Equal("2", await db.OneAsync("SELECT count(*) FROM shop_address"));
        var work = await db.OneAsync("SELECT id FROM shop_address WHERE is_default");
        await guest.PostAsync($"{Root}/account/addresses/{work}/remove", new { });
        Assert.Equal("Home", await db.OneAsync("SELECT label FROM shop_address WHERE is_default"));
        await guest.PostAsync($"{Root}/signout", new { });
        Assert.Equal(HttpStatusCode.NotFound, await guest.StatusAsync(receipt));
        Assert.Equal("1", await db.OneAsync("SELECT count(*) FROM shop_session WHERE revoked_at IS NOT NULL"));
        Assert.DoesNotContain(
            code,
            await db.OneAsync("SELECT string_agg(payload::text,'') FROM audit_log WHERE command LIKE 'shop.login.%'")
        );
    }

    [Fact]
    public async Task A_resend_does_not_reset_guesses_and_login_and_send_caps_are_enforced()
    {
        await using var db = await Database.EmptyAsync();
        await OnlineShop.OpenAsync(db);
        using var sms = new FakePaystack();
        await using var box = await Box.StartAsync(db);
        Texts(box, sms);
        await SignupTests.EnableAsync(box, sms);
        await using var aster = await box.StartSiblingAsync("aster");
        using var browser = new Browser(aster.Address);
        var form = new { phone = "0246789012" };
        await browser.PostAsync($"{Root}/signin", form);
        var login = await db.OneAsync("SELECT id FROM shop_login");
        var path = $"{Root}/signin/{login}";
        for (var i = 1; i <= 5; i++)
        {
            await Until.TrueAsync(() => Task.FromResult(sms.Asked.Count(a => a.Path == Send) == Math.Min(3, i)));
            var current = Text(sms);
            await browser.PostAsync($"{path}/verify", new { code = current == "100000" ? "100001" : "100000" });
            await browser.PostAsync($"{path}/resend", new { });
        }
        await browser.PostAsync($"{path}/verify", new { code = Text(sms) });
        Assert.Equal("3|5", await db.OneAsync("SELECT sends||'|'||attempts FROM shop_login"));
        Assert.Equal("0", await db.OneAsync("SELECT count(*) FROM shop_session"));
        for (var i = 0; i < 5; i++)
            await browser.PostAsync($"{Root}/signin", form);
        Assert.Equal("5", await db.OneAsync("SELECT count(*) FROM shop_login"));
    }

    internal static string Text(FakePaystack sms) => ((string)sms.Asked.Last(a => a.Path == Send).Body!["message"]!)[..6];
}
