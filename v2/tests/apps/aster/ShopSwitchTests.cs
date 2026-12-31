using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

public sealed class ShopSwitchTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Changing_payment_delivers_once_and_returns_the_extra_charge_whichever_arrives_first(bool cardFirst)
    {
        await using var db = await Database.EmptyAsync();
        var shop = await OnlineShop.OpenAsync(db);
        var basket = await shop.BasketAsync(("MILO-400", 1000));
        var order = await shop.PlaceAsync(basket);
        using var provider = new FakePaystack();
        HostedCheckout.Initialize(provider);
        provider.Say("/charge", "pending");
        provider.Answers["/refund"] = () => (200, """{"status":true,"data":{"status":"pending","id":43}}""");
        await using var box = await Box.StartAsync(db, provider.Address);
        await SignupTests.EnableAsync(box, provider);
        await using var aster = await box.StartSiblingAsync("aster");
        using var guest = new Browser(aster.Address);
        var url = $"/shop/makola/orders/{order}";
        var card = new { key = basket.Key, method = "card" };
        await guest.PostAsync($"{url}/pay", card);
        var first = await db.OneAsync("SELECT id FROM order_payment");
        var wallet = new
        {
            key = basket.Key,
            method = "momo",
            network = "mtn",
            phone = "+233 24 999 0021",
            replace = first,
        };
        await guest.PostAsync($"{url}/pay", wallet with { phone = "not a number" });
        await guest.PostAsync($"{url}/pay", wallet with { replace = Guid.NewGuid().ToString() });
        Assert.Equal("pending", await db.OneAsync("SELECT status FROM order_payment"));
        var page = await guest.PostAsync($"{url}/pay", wallet);
        Assert.DoesNotContain("0249990021", page);
        Assert.Equal("expired", await db.OneAsync($"SELECT status FROM order_payment WHERE id='{first}'"));
        var second = await db.OneAsync("SELECT id FROM order_payment WHERE method='momo'");
        await guest.PostAsync($"{url}/pay", card);
        await guest.PostAsync($"{url}/pay", wallet);
        Assert.Contains(
            "That request is still open",
            await guest.PostAsync($"{url}/pay", wallet with { replace = second, phone = "0249990021" })
        );
        await Until.TrueAsync(() => Task.FromResult(provider.Asked.Any(a => a.Path == "/charge")), () => box.Log);
        var charge = Assert.Single(provider.Asked, a => a.Path == "/charge");
        Assert.Equal("0249990021", (string?)charge.Body!["mobile_money"]!["phone"]);
        Assert.Equal("2", await db.OneAsync("SELECT count(*) FROM order_payment"));
        var extra = cardFirst ? second : first;
        await HostedCheckout.NotifyAsync(box, cardFirst ? first : second, 6890);
        await HostedCheckout.NotifyAsync(box, extra, 6890);
        await HostedCheckout.NotifyAsync(box, extra, 6890);
        await Until.TrueAsync(
            async () => await db.OneAsync("SELECT count(*) FROM order_refund WHERE provider_reference='43'") == "1",
            () => box.Log
        );
        Assert.Single(provider.Asked, a => a.Path == "/refund");
        Assert.Equal(extra, await db.OneAsync("SELECT order_payment_id FROM order_refund WHERE reason='duplicate_payment'"));
        Assert.Equal("1", await db.OneAsync("SELECT count(*) FROM journal_entry WHERE source='order'"));
        Assert.Equal("1", await db.OneAsync("SELECT count(*) FROM order_receipt"));
        Assert.Equal("1", await db.OneAsync("SELECT count(*) FROM stock_movement WHERE reason='sale'"));
        Assert.Contains("\"refund\":\"requested\"", await guest.ReadAsync($"{url}?t={basket.Key}"));
    }

    [Fact]
    public async Task A_wallet_waiting_for_a_code_can_be_explicitly_replaced_without_confirming_it()
    {
        await using var db = await Database.EmptyAsync();
        var shop = await OnlineShop.OpenAsync(db);
        var basket = await shop.BasketAsync(("MILO-400", 1000));
        var order = await shop.PlaceAsync(basket);
        using var provider = new FakePaystack();
        HostedCheckout.Initialize(provider);
        provider.Say("/charge", "send_otp");
        await using var box = await Box.StartAsync(db, provider.Address);
        await SignupTests.EnableAsync(box, provider);
        await using var aster = await box.StartSiblingAsync("aster");
        using var guest = new Browser(aster.Address);
        var url = $"/shop/makola/orders/{order}/pay";
        await guest.PostAsync(
            url,
            new
            {
                key = basket.Key,
                method = "momo",
                network = "mtn",
                phone = "0249990021",
            }
        );
        await Until.TrueAsync(async () => await db.OneAsync("SELECT status FROM order_payment") == "otp", () => box.Log);
        var first = await db.OneAsync("SELECT id FROM order_payment");
        await guest.PostAsync(
            url,
            new
            {
                key = basket.Key,
                method = "card",
                replace = first,
            }
        );
        Assert.Equal("expired", await db.OneAsync($"SELECT status FROM order_payment WHERE id='{first}'"));
        Assert.Equal("pending", await db.OneAsync("SELECT status FROM order_payment WHERE method='card'"));
        Assert.Single(provider.Asked, a => a.Path == "/charge");
    }
}
