using System.Net;
using System.Security.Cryptography;
using System.Text;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

public sealed class SignupTests
{
    internal const string Secret = "shopper-signup-only-disposable-credential";
    internal const string Password = "owner-two-test-secret";
    internal static readonly object Form = new
    {
        name = "Naa Ansa",
        shopName = "Ansa Foods",
        email = "owner@example.test",
        shopCode = "ansa",
        offer = "box",
    };

    internal static async Task EnableAsync(Box box, FakePaystack mail)
    {
        await box.KillAsync();
        box.Settings["SHOPPER_PUBLIC_ORIGIN"] = box.Address.ToString();
        Configure(box, mail);
        await box.StartAsync();
    }

    internal static void Configure(Box box, FakePaystack mail)
    {
        box.Settings["SHOPPER_LINK_SECRET"] = Secret;
        box.Settings["SHOPPER_EMAIL_KEY"] = FakePaystack.Key;
        box.Settings["SHOPPER_EMAIL_FROM"] = "accounts@shopper.test";
        box.Settings["SHOPPER_EMAIL_ADDRESS"] = mail.Address.ToString();
        mail.Answers["/emails"] = () => (200, """{"id":"sent"}""");
    }

    internal static async Task<string> StartAsync(Browser browser, FakePaystack mail, Box box, object form)
    {
        var sent = await browser.PostAsync("/signup", form);
        Assert.Contains(@"""component"":""signup\u002Fsent""", sent);
        await Until.TrueAsync(() => Task.FromResult(mail.Asked.Any(a => a.Path == "/emails")), () => box.Log);
        var text = (string)mail.Asked.Last(a => a.Path == "/emails").Body!["text"]!;
        var link = new Uri(text.Split('\n').Single(line => line.StartsWith(box.Address.ToString(), StringComparison.Ordinal)));
        Assert.DoesNotContain(link.Query, sent);
        return link.PathAndQuery;
    }

    [Fact]
    public async Task Only_a_mailed_link_can_provision_an_owner_and_that_owner_can_reenter_the_right_shop()
    {
        await using var database = await Database.EmptyAsync();
        await DemoRegister.CreateAsync(database);
        using var mail = new FakePaystack();
        await using var box = await Box.StartAsync(database);
        using var guest = new Browser(box.Address);
        Assert.Equal(HttpStatusCode.NotFound, await guest.StatusAsync("/signup"));
        await EnableAsync(box, mail);
        var path = await StartAsync(guest, mail, box, Form);
        var id = await database.OneAsync("SELECT id FROM registration_request");
        var token = Convert.ToHexStringLower(
            HMACSHA256.HashData(Encoding.UTF8.GetBytes(Secret), Encoding.UTF8.GetBytes($"shopper:registration:{id}"))
        );
        Assert.Equal($"/signup/{id}?token={token}", path);
        Assert.Equal(HttpStatusCode.NotFound, await guest.StatusAsync(path + "bad"));
        await guest.PostAsync($"/signup/{id}", new { token = "bad", password = Password });
        Assert.Equal("1", await database.OneAsync("SELECT count(*) FROM org"));
        Assert.Contains("Ansa Foods", await guest.ReadAsync(path));
        Assert.Contains("Ansa Foods", await guest.ReadAsync($"/verify-registration?id={id}&token={token}"));
        Assert.Equal(HttpStatusCode.NotFound, await guest.StatusAsync($"/verify-registration?id={id}&token=no"));
        var data = new { token, password = Password };
        var result = await guest.PostAsync($"/signup/{id}", data);
        Assert.Contains(@"""component"":""billing\u002Flicence""", result);
        await guest.PostAsync($"/signup/{id}", data);
        Assert.Equal("2", await database.OneAsync("SELECT count(*) FROM org"));
        Assert.Equal("1", await database.OneAsync($"SELECT count(*) FROM member WHERE org_id='{id}'"));
        Assert.Equal("relay", await database.OneAsync($"SELECT mode FROM org WHERE id='{id}'"));
        Assert.Equal("0", await database.OneAsync($"SELECT count(*) FROM subscription WHERE org_id='{id}'"));
        await Until.TrueAsync(
            async () => await database.OneAsync("SELECT count(*) FROM registration_workflow_run WHERE status='completed'") == "2",
            () => box.Log
        );
        using var staff = new Browser(box.Address);
        var loggedIn = await staff.PostAsync(
            "/sign-in",
            new
            {
                shopCode = "ansa",
                email = "owner@example.test",
                password = Password,
            }
        );
        Assert.Contains("Naa Ansa", loggedIn);
        Assert.DoesNotContain("Ama Owusu", loggedIn);
        Assert.DoesNotContain(token, await database.OneAsync("SELECT string_agg(payload::text,'') FROM registration_audit_log"));
    }

    [Fact]
    public async Task The_cloud_offer_starts_setup_and_billing_and_an_expired_link_cannot_be_used()
    {
        await using var database = await Database.EmptyAsync();
        using var mail = new FakePaystack();
        await using var box = await Box.StartAsync(database);
        await EnableAsync(box, mail);
        using var guest = new Browser(box.Address);
        var path = await StartAsync(
            guest,
            mail,
            box,
            new
            {
                name = "Esi",
                shopName = "Gari",
                shopCode = "gari",
                email = "esi@example.test",
                offer = "cloud",
            }
        );
        var parts = path.Split("?token=");
        Assert.Contains("Esi", await guest.PostAsync(parts[0], new { token = parts[1], password = Password }));
        Assert.Equal("1", await database.OneAsync("SELECT count(*) FROM subscription"));
        Assert.Equal("setup", await database.OneAsync("SELECT status FROM onboarding"));
        using var another = new Browser(box.Address);
        await another.PostAsync("/signup", Form);
        await Until.TrueAsync(() => Task.FromResult(mail.Asked.Count(a => a.Path == "/emails") == 2), () => box.Log);
        var text = (string)mail.Asked.Last(a => a.Path == "/emails").Body!["text"]!;
        var expired = new Uri(text.Split('\n').Single(line => line.StartsWith(box.Address.ToString(), StringComparison.Ordinal)));
        await database.RunAsync("UPDATE registration_request SET expires_at=now() WHERE completed_at IS NULL");
        Assert.Equal(HttpStatusCode.NotFound, await another.StatusAsync(expired.PathAndQuery));
    }
}
