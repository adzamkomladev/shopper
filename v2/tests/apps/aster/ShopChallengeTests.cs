using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

public sealed class ShopChallengeTests
{
    internal static void Configure(Box box, FakePaystack service)
    {
        box.Settings["SHOPPER_TURNSTILE_SITE"] = "public-site";
        box.Settings["SHOPPER_TURNSTILE_SECRET"] = FakePaystack.Key;
        box.Settings["SHOPPER_TURNSTILE_ADDRESS"] = service.Address.ToString();
        service.Answers["/turnstile/v0/siteverify"] = () =>
        {
            var answer = service.Asked.Last(call => call.Path == "/turnstile/v0/siteverify").Body;
            return (string?)answer?["response"] switch
            {
                "passed-signin" => (200, """{"success":true,"action":"signin","hostname":"127.0.0.1"}"""),
                "passed-order" => (200, """{"success":true,"action":"order","hostname":"127.0.0.1"}"""),
                _ => (200, """{"success":false}"""),
            };
        };
    }

    [Fact]
    public async Task Hosted_sign_in_and_checkout_check_the_answer_before_spending_texts_or_holding_stock()
    {
        await using var db = await Database.EmptyAsync();
        var shop = await OnlineShop.OpenAsync(db);
        using var provider = new FakePaystack();
        await using var box = await Box.StartAsync(db);
        ShopAccountTests.Texts(box, provider);
        Configure(box, provider);
        await SignupTests.EnableAsync(box, provider);
        await using var aster = await box.StartSiblingAsync("aster");
        using var guest = new Browser(aster.Address);
        const string root = "/shop/makola";
        var phone = new { phone = "0241234567" };
        await guest.PostAsync($"{root}/signin", phone);
        Assert.Equal("0", await db.OneAsync("SELECT count(*) FROM shop_login"));
        guest.Challenge("passed-order");
        await guest.PostAsync($"{root}/signin", phone);
        Assert.Equal("0", await db.OneAsync("SELECT count(*) FROM shop_login"));
        guest.Challenge("passed-signin");
        await guest.PostAsync($"{root}/signin", phone);
        Assert.Equal("1", await db.OneAsync("SELECT count(*) FROM shop_login"));
        await guest.PostAsync($"{root}/cart", new { product = await shop.ProductAsync("MILO-400"), quantity = "1" });
        var form = await ShopPageTests.FormAsync(guest, shop, 689000);
        await guest.PostAsync($"{root}/orders", form);
        Assert.Equal("0", await db.OneAsync("SELECT count(*) FROM stock_hold"));
        guest.Challenge("passed-order");
        await guest.PostAsync($"{root}/orders", form);
        Assert.Equal("1", await db.OneAsync("SELECT count(*) FROM stock_hold"));
        Assert.DoesNotContain("passed-order", box.Log);
    }
}
