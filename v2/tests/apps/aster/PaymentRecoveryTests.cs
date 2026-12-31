using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

public sealed class PaymentRecoveryTests
{
    [Fact]
    public async Task A_refused_prompt_fails_at_once_and_the_same_wallet_can_try_again()
    {
        await using var db = await Database.EmptyAsync();
        var shop = await OnlineShop.OpenAsync(db);
        var basket = await shop.BasketAsync(("MILO-400", 1000));
        var url = $"/shop/makola/orders/{await shop.PlaceAsync(basket)}";
        using var provider = new FakePaystack();
        provider.Answers["/charge"] = () => (400, """{"status":false,"message":"Invalid phone number"}""");
        await using var box = await Box.StartAsync(db, provider.Address);
        await SignupTests.EnableAsync(box, provider);
        await using var aster = await box.StartSiblingAsync("aster");
        using var guest = new Browser(aster.Address);
        var form = new
        {
            key = basket.Key,
            method = "momo",
            network = "mtn",
        };
        await guest.PostAsync($"{url}/pay", form);
        await Until.TrueAsync(
            async () => await db.OneAsync("SELECT status FROM order_payment") == "failed",
            () => aster.Log + box.Log
        );
        provider.Say("/charge", "send_otp");
        await guest.PostAsync($"{url}/pay", form);
        await Until.TrueAsync(
            async () => await db.OneAsync("SELECT count(*) FROM order_payment WHERE status='otp'") == "1",
            () => aster.Log + box.Log
        );
        // A refused code says nothing about the original charge.
        provider.Answers["/charge/submit_otp"] = () => (400, """{"status":false,"message":"Not allowed"}""");
        var payment = await db.OneAsync("SELECT id FROM order_payment WHERE status='otp'");
        await guest.PostAsync(
            $"{url}/pay/code",
            new
            {
                key = basket.Key,
                payment,
                code = "501238",
            }
        );
        Assert.Single(provider.Asked, a => a.Path == "/charge/submit_otp");
        Assert.Equal("pending", await db.OneAsync($"SELECT status FROM order_payment WHERE id='{payment}'"));
    }

    [Fact]
    public async Task A_card_setup_cut_short_can_be_repeated_only_after_the_provider_timeout()
    {
        await using var db = await Database.EmptyAsync();
        var shop = await OnlineShop.OpenAsync(db);
        var basket = await shop.BasketAsync(("MILO-400", 1000));
        var url = $"/shop/makola/orders/{await shop.PlaceAsync(basket)}";
        using var provider = new FakePaystack();
        using var killed = new ManualResetEventSlim();
        provider.Answers["/transaction/initialize"] = () =>
        {
            killed.Wait(TimeSpan.FromSeconds(20));
            return null;
        };
        await using var box = await Box.StartAsync(db, provider.Address);
        await SignupTests.EnableAsync(box, provider);
        await using var aster = await box.StartSiblingAsync("aster");
        using var guest = new Browser(aster.Address);
        var cut = guest.PostAsync($"{url}/pay", new { key = basket.Key, method = "card" });
        await Until.TrueAsync(
            () => Task.FromResult(provider.Asked.Any(a => a.Path == "/transaction/initialize")),
            () => aster.Log + box.Log
        );
        await aster.KillAsync();
        killed.Set();
        await Assert.ThrowsAnyAsync<HttpRequestException>(() => cut);
        HostedCheckout.Initialize(provider);
        await aster.StartAsync();
        var first = await db.OneAsync("SELECT id FROM order_payment WHERE status='pending' AND checkout_url IS NULL");
        var again = new
        {
            key = basket.Key,
            method = "card",
            replace = first,
        };
        await db.RunAsync("UPDATE order_payment SET created_at=now()");
        await guest.PostAsync($"{url}/pay", again);
        Assert.Equal("1", await db.OneAsync("SELECT count(*) FROM order_payment"));
        await db.RunAsync("UPDATE order_payment SET created_at=now()-interval '1 minute'");
        Assert.DoesNotContain("checkout.paystack.com", await guest.PostAsync($"{url}/pay", again with { replace = null! }));
        Assert.Contains("checkout.paystack.com", await guest.PostAsync($"{url}/pay", again));
        Assert.Equal("expired", await db.OneAsync($"SELECT status FROM order_payment WHERE id='{first}'"));
        var second = await db.OneAsync("SELECT id FROM order_payment WHERE status='pending'");
        await db.RunAsync("UPDATE order_payment SET created_at=created_at-interval '1 minute'");
        await guest.PostAsync($"{url}/pay", again with { replace = second });
        Assert.Equal("2", await db.OneAsync("SELECT count(*) FROM order_payment"));
    }
}
