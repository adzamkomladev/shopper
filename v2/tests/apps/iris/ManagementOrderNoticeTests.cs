using Shopper.Contracts;
using Shopper.Persistence.Commands;
using Shopper.Sync;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

public sealed class ManagementOrderNoticeTests
{
    [Fact]
    public async Task Decline_never_sends_stale_paid_text_or_email_and_explains_pending_refund()
    {
        await using var db = await Database.EmptyAsync();
        var shop = await OnlineShop.OpenAsync(db);
        var basket = await shop.BasketAsync(("MILO-400", 1000));
        var request = await shop.RequestAsync(basket);
        var order = await shop.Orders.PlaceAsync(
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
        provider.Answers["/refund"] = () => (200, """{"status":true,"data":{"status":"pending","id":43}}""");
        await using var box = await Box.StartAsync(db, provider.Address);
        ShopAccountTests.Texts(box, provider);
        await SignupTests.EnableAsync(box, provider);
        await using var aster = await box.StartSiblingAsync("aster");
        using var guest = new Browser(aster.Address);
        await guest.PostAsync($"/shop/makola/orders/{order}/pay", new { key = basket.Key, method = "card" });
        var reference = (string)Assert.Single(provider.Asked, x => x.Path == "/transaction/initialize").Body!["reference"]!;
        HostedCheckout.Verify(provider, reference, 6890);
        await HostedCheckout.NotifyAsync(box, reference, 6890);
        await Until.TrueAsync(
            async () =>
                await db.OneAsync(
                    $"SELECT count(*) FROM online_order WHERE id='{order}' AND sms_sent_at IS NOT NULL AND email_sent_at IS NOT NULL"
                ) == "1",
            () => box.Log
        );
        using var client = new ShopClient(box.Address, new ServerTrust(null));
        var owner = await client.ManageAsync("ama@makola.test", "makola-owner", "makola");
        var row = Assert.Single((await client.DeskAsync("orders", "", "", 0, owner.Token)).Rows, x => x.Id == order.ToString());
        var texts = provider.Asked.Count(x => x.Path == ShopAccountTests.Send);
        var emails = provider.Asked.Count(x => x.Path == "/emails");
        await client.SubmitAsync(
            new DeskEdit("orders", "decline", Guid.CreateVersion7(), row.Id, row.Version, new()),
            owner.Token
        );
        await db.RunAsync($"UPDATE online_order SET sms_sent_at=NULL,email_sent_at=NULL WHERE id='{order}'");
        using var producer = new JobProducer(db);
        await producer.Commands.RunAsync("test.stale.notices", new CommandContext(shop.Context.OrgId, "test"), scope =>
        {
            scope.Stage(new OrderTextDue(shop.Context.OrgId, order, false));
            scope.Stage(new OrderConfirmed(shop.Context.OrgId, order));
            return Task.FromResult(new Outcome<bool>(true, null));
        });
        await Until.TrueAsync(
            async () =>
                await db.OneAsync($"SELECT count(*) FROM audit_log WHERE command='order.status.told' AND entity_id='{order}'")
                == "1",
            () => box.Log,
            30
        );
        await Task.Delay(2000);
        var after = provider.Asked.Where(x => x.Path == ShopAccountTests.Send).Skip(texts).ToArray();
        var text = (string)Assert.Single(after).Body!["message"]!;
        Assert.Contains("refund", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("refunded", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("paid", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("collect", text, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(emails, provider.Asked.Count(x => x.Path == "/emails"));
        Assert.Equal(
            "1",
            await db.OneAsync(
                $"SELECT count(*) FROM online_order_event WHERE order_id='{order}' AND status='refunded' AND notified_at IS NOT NULL"
            )
        );
    }

    [Theory]
    [InlineData("pickup")]
    [InlineData("delivery")]
    public async Task Fulfilment_notices_follow_the_actual_handover(string mode)
    {
        await using var db = await Database.EmptyAsync();
        var shop = await OnlineShop.OpenAsync(db);
        var basket = await shop.BasketAsync(("MILO-400", 1000));
        var order = await shop.PlaceAsync(basket, mode);
        using var provider = new FakePaystack();
        HostedCheckout.Initialize(provider);
        await using var box = await Box.StartAsync(db, provider.Address);
        ShopAccountTests.Texts(box, provider);
        await SignupTests.EnableAsync(box, provider);
        await using var aster = await box.StartSiblingAsync("aster");
        using var guest = new Browser(aster.Address);
        await guest.PostAsync($"/shop/makola/orders/{order}/pay", new { key = basket.Key, method = "card" });
        var reference = (string)Assert.Single(provider.Asked, x => x.Path == "/transaction/initialize").Body!["reference"]!;
        var amount = mode == "delivery" ? 8890 : 6890;
        HostedCheckout.Verify(provider, reference, amount);
        await HostedCheckout.NotifyAsync(box, reference, amount);
        await Until.TrueAsync(
            async () =>
                await db.OneAsync($"SELECT count(*) FROM online_order WHERE id='{order}' AND sms_sent_at IS NOT NULL") == "1",
            () => box.Log
        );
        var texts = provider.Asked.Count(x => x.Path == ShopAccountTests.Send);
        using var client = new ShopClient(box.Address, new ServerTrust(null));
        var owner = await client.ManageAsync("ama@makola.test", "makola-owner", "makola");
        var actions =
            mode == "delivery"
                ? new[] { "accept", "pick", "ready", "dispatch", "complete" }
                : new[] { "accept", "pick", "ready", "complete" };
        foreach (var action in actions)
        {
            var row = Assert.Single((await client.DeskAsync("orders", "", "", 0, owner.Token)).Rows, x =>
                x.Id == order.ToString()
            );
            await client.SubmitAsync(
                new DeskEdit("orders", action, Guid.CreateVersion7(), row.Id, row.Version, new()),
                owner.Token
            );
            var status =
                action == "dispatch" ? "out_for_delivery"
                : action == "complete" ? "completed"
                : action;
            if (action == "ready" && mode == "pickup" || action is "dispatch" || action == "complete" && mode == "delivery")
                await Until.TrueAsync(
                    async () =>
                        await db.OneAsync(
                            $"SELECT count(*) FROM online_order_event WHERE order_id='{order}' AND status='{status}' AND notified_at IS NOT NULL"
                        ) == "1",
                    () => box.Log,
                    30
                );
        }
        await Task.Delay(2000);
        var sent = provider
            .Asked.Where(x => x.Path == ShopAccountTests.Send)
            .Skip(texts)
            .Select(x => (string)x.Body!["message"]!)
            .ToArray();
        Assert.Equal(mode == "delivery" ? 2 : 1, sent.Length);
        if (mode == "pickup")
            Assert.Contains(sent, x => x.Contains("ready", StringComparison.OrdinalIgnoreCase));
        else
        {
            Assert.Contains(sent, x => x.Contains("way", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(sent, x => x.Contains("delivered", StringComparison.OrdinalIgnoreCase));
        }
        var silent = mode == "pickup" ? "completed" : "ready";
        Assert.Equal(
            "0",
            await db.OneAsync(
                $"SELECT count(*) FROM online_order_event WHERE order_id='{order}' AND status='{silent}' AND notified_at IS NOT NULL"
            )
        );
        Assert.Equal(
            mode == "delivery" ? "2" : "1",
            await db.OneAsync($"SELECT count(*) FROM audit_log WHERE command='order.status.told' AND entity_id='{order}'")
        );
    }
}
