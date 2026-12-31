using System.Net;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

public sealed class ShopPaymentTests
{
    [Fact]
    public async Task Paid_once_with_tax_receipt_stock_journal_and_no_public_access_by_id()
    {
        await using var database = await Database.EmptyAsync();
        var shop = await OnlineShop.OpenAsync(database);
        var basket = await shop.BasketAsync(("MILO-400", 1000));
        var request = await shop.RequestAsync(basket, "delivery");
        var id = await shop.Orders.PlaceAsync(
            shop.Context,
            shop.Branch,
            basket,
            request with
            {
                Email = "esi@example.test",
            },
            default
        );
        using var provider = new FakePaystack();
        HostedCheckout.Initialize(provider);
        await using var box = await Box.StartAsync(database, provider.Address);
        ShopAccountTests.Texts(box, provider);
        await SignupTests.EnableAsync(box, provider);
        await using var aster = await box.StartSiblingAsync("aster");
        using var guest = new Browser(aster.Address);
        var url = $"/shop/makola/orders/{id}";
        var follow = $"{url}?t={basket.Key}";
        await guest.PostAsync($"{url}/pay", new { key = Guid.NewGuid(), method = "card" });
        Assert.Empty(provider.Asked);
        var form = new { key = basket.Key, method = "card" };
        var page = await guest.PostAsync($"{url}/pay", form);
        Assert.Contains("checkout.paystack.com", page);
        await guest.PostAsync($"{url}/pay", form);
        var init = Assert.Single(provider.Asked, a => a.Path == "/transaction/initialize").Body!;
        Assert.Equal(8890L, (long)init["amount"]!);
        var reference = (string)init["reference"]!;
        await HostedCheckout.NotifyAsync(box, reference, 99);
        Assert.Equal("placed", await database.OneAsync("SELECT status FROM online_order"));
        HostedCheckout.Verify(provider, reference, 8890);
        // The confirmation page refreshes its props in the background. Only an explicit check asks Paystack.
        using var refresh = new HttpRequestMessage(HttpMethod.Get, $"{follow}&reference={reference}");
        refresh.Headers.Add("X-Inertia-Partial-Data", "order,payment");
        using var response = await aster.Http.SendAsync(refresh);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.DoesNotContain(provider.Asked, call => call.Path.Contains("/verify/", StringComparison.Ordinal));
        await guest.ReadAsync($"{follow}&reference={reference}");
        await HostedCheckout.NotifyAsync(box, reference, 8890);
        Assert.Contains("\"status\":\"paid\"", await guest.ReadAsync(follow));
        Assert.Equal(
            "1",
            await database.OneAsync("SELECT count(*) FROM stock_movement WHERE reason='sale' AND order_id IS NOT NULL")
        );
        Assert.Equal("0", await database.OneAsync("SELECT count(*) FROM stock_hold WHERE released_at IS NULL"));
        Assert.Equal("1", await database.OneAsync("SELECT count(*) FROM journal_entry WHERE source='order'"));
        Assert.Equal("0", await database.OneAsync("SELECT sum(amount) FROM journal_line"));
        Assert.Equal("2", await database.OneAsync("SELECT count(*) FROM order_report_line"));
        Assert.Equal("1", await database.OneAsync("SELECT count(*) FROM fiscal_doc WHERE order_id IS NOT NULL"));
        Assert.Contains("-W-000001", await database.OneAsync("SELECT receipt_number FROM online_order"));
        Assert.Equal(HttpStatusCode.NotFound, await guest.StatusAsync($"{url}/receipt"));
        var file = await guest.ReadAsync($"{url}/receipt?t={basket.Key}");
        Assert.StartsWith("%PDF", file);
        await Until.TrueAsync(
            async () => await database.OneAsync("SELECT count(*) FROM online_order WHERE email_sent_at IS NOT NULL") == "1",
            () => box.Log
        );
        var mail = Assert.Single(provider.Asked, a => a.Path == "/emails").Body!;
        Assert.Equal(
            file,
            System.Text.Encoding.UTF8.GetString(Convert.FromBase64String((string)mail["attachments"]![0]!["content"]!))
        );
        await Until.TrueAsync(() => Task.FromResult(provider.Asked.Any(a => a.Path == ShopAccountTests.Send)), () => box.Log);
        var text = Assert.Single(provider.Asked, a => a.Path == ShopAccountTests.Send).Body!;
        Assert.Contains("-W-000001", (string?)text["message"]);
        await box.KillAsync();
        await box.StartAsync();
        Assert.Equal(file, await guest.ReadAsync($"{url}/receipt?t={basket.Key}"));
        using var sdc = new FakeSdc();
        await box.KillAsync();
        box.Sdc = sdc.Address;
        await box.StartAsync();
        await Until.TrueAsync(async () => await database.OneAsync("SELECT status FROM fiscal_doc") == "accepted", () => box.Log);
        var signed = await guest.ReadAsync($"{url}/receipt?t={basket.Key}");
        Assert.Contains("SDC-TEST-01", signed);
        Assert.Equal(signed, await guest.ReadAsync($"{url}/receipt?t={basket.Key}"));
        await Until.TrueAsync(
            async () =>
                await database.OneAsync("SELECT count(*) FROM workflow_run WHERE type='order-payment' AND status='completed'")
                == "1",
            () => box.Log,
            seconds: 55
        );
    }

    [Fact]
    public async Task A_late_payment_after_cancellation_is_owed_back_once_and_does_not_sell_released_goods()
    {
        await using var database = await Database.EmptyAsync();
        var shop = await OnlineShop.OpenAsync(database);
        var basket = await shop.BasketAsync(("MILO-400", 1000));
        var id = await shop.PlaceAsync(basket);
        using var provider = new FakePaystack();
        HostedCheckout.Initialize(provider);
        await using var box = await Box.StartAsync(database, provider.Address);
        await SignupTests.EnableAsync(box, provider);
        await using var aster = await box.StartSiblingAsync("aster");
        using var guest = new Browser(aster.Address);
        var url = $"/shop/makola/orders/{id}";
        await guest.PostAsync($"{url}/pay", new { key = basket.Key, method = "card" });
        var reference = await database.OneAsync("SELECT id FROM order_payment");
        provider.Answers["/refund"] = () => (200, """{"status":true,"data":{"status":"pending","id":43}}""");
        await guest.PostAsync($"{url}/cancel", new { key = basket.Key });
        await HostedCheckout.NotifyAsync(box, reference, 6890);
        await HostedCheckout.NotifyAsync(box, reference, 6890);
        Assert.Equal("cancelled", await database.OneAsync("SELECT status FROM online_order"));
        Assert.Equal("0", await database.OneAsync("SELECT count(*) FROM stock_movement WHERE reason='sale'"));
        Assert.Equal("late_payment|689000", await database.OneAsync("SELECT reason||'|'||amount FROM order_refund"));
        Assert.Equal("0", await database.OneAsync("SELECT count(*) FROM journal_entry WHERE source='order'"));
        await Until.TrueAsync(
            async () => await database.OneAsync("SELECT coalesce(provider_reference,'') FROM order_refund") == "43",
            () => box.Log
        );
        var refund = Assert.Single(provider.Asked, a => a.Path == "/refund").Body!;
        Assert.Equal(reference, (string?)refund["transaction"]);
        Assert.Equal(6890L, (long)refund["amount"]!);
        var sent = FakePaystack.Event(
            "refund.processed",
            $$"""{"transaction_reference":"{{reference}}","amount":6890,"currency":"GHS","id":43}"""
        );
        using var notice = new HttpRequestMessage(HttpMethod.Post, "/api/webhooks/paystack")
        {
            Content = new ByteArrayContent(sent.Body),
        };
        notice.Headers.Add(sent.Header, sent.Value);
        Assert.Equal(HttpStatusCode.OK, (await box.Http.SendAsync(notice)).StatusCode);
        Assert.Equal("processed", await database.OneAsync("SELECT status FROM order_refund"));
    }
}
