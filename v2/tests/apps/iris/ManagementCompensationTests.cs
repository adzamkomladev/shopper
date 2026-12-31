using System.Net;
using Shopper.Contracts;
using Shopper.Sync;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

public sealed class ManagementCompensationTests
{
    [Theory]
    [InlineData("decline", "paid")]
    [InlineData("cancel", "accepted")]
    [InlineData("cancel", "picking")]
    [InlineData("cancel", "ready")]
    public async Task Paid_order_compensation_restores_stock_and_books_and_queues_one_refund(string action, string stage)
    {
        await using var db = await Database.EmptyAsync();
        var shop = await OnlineShop.OpenAsync(db);
        var basket = await shop.BasketAsync(("MILO-400", 1000));
        var order = await shop.PlaceAsync(basket);
        using var provider = new FakePaystack();
        HostedCheckout.Initialize(provider);
        provider.Answers["/refund"] = () => (200, """{"status":true,"data":{"status":"pending","id":43}}""");
        await using var box = await Box.StartAsync(db, provider.Address);
        await SignupTests.EnableAsync(box, provider);
        await using var aster = await box.StartSiblingAsync("aster");
        using var guest = new Browser(aster.Address);
        await guest.PostAsync($"/shop/makola/orders/{order}/pay", new { key = basket.Key, method = "card" });
        var reference = (string)Assert.Single(provider.Asked, x => x.Path == "/transaction/initialize").Body!["reference"]!;
        HostedCheckout.Verify(provider, reference, 6890);
        await HostedCheckout.NotifyAsync(box, reference, 6890);
        Assert.Equal("paid", await db.OneAsync($"SELECT status FROM online_order WHERE id='{order}'"));
        Assert.Equal(
            "-1000",
            await db.OneAsync($"SELECT sum(quantity_thousandths) FROM stock_movement WHERE order_id='{order}'")
        );
        Assert.Equal("1", await db.OneAsync($"SELECT count(*) FROM fiscal_doc WHERE order_id='{order}'"));
        using var client = new ShopClient(box.Address, new ServerTrust(null));
        var owner = await client.ManageAsync("ama@makola.test", "makola-owner", "makola");
        async Task<DeskRow> Row() =>
            Assert.Single((await client.DeskAsync("orders", "", "", 0, owner.Token)).Rows, x => x.Id == order.ToString());
        if (action == "cancel")
        {
            var paid = await Row();
            await client.SubmitAsync(
                new DeskEdit("orders", "accept", Guid.CreateVersion7(), paid.Id, paid.Version, new()),
                owner.Token
            );
        }
        if (stage is "picking" or "ready")
        {
            var accepted = await Row();
            await client.SubmitAsync(
                new DeskEdit("orders", "pick", Guid.CreateVersion7(), accepted.Id, accepted.Version, new()),
                owner.Token
            );
        }
        if (stage == "ready")
        {
            var picking = await Row();
            await client.SubmitAsync(
                new DeskEdit("orders", "ready", Guid.CreateVersion7(), picking.Id, picking.Version, new()),
                owner.Token
            );
        }
        var row = await Row();
        await db.RunAsync(
            """
            DELETE FROM role_permission WHERE role_id IN (
              SELECT m.role_id FROM member m JOIN "user" u ON u.id=m.user_id WHERE u.email='efua@makola.test'
            ) AND permission_id=(SELECT id FROM permission WHERE code='order.fulfil')
            """
        );
        var cashier = await client.ManageAsync("efua@makola.test", "makola-cashier", "makola");
        await Assert.ThrowsAsync<ServerRefused>(() =>
            client.SubmitAsync(new DeskEdit("orders", action, Guid.CreateVersion7(), row.Id, row.Version, new()), cashier.Token)
        );
        Assert.Contains(row.Actions, x => x.Key == action);
        var request = new DeskEdit("orders", action, Guid.CreateVersion7(), row.Id, row.Version, new());
        await client.SubmitAsync(request, owner.Token);
        await client.SubmitAsync(request, owner.Token);
        await Until.TrueAsync(() => Task.FromResult(provider.Asked.Any(x => x.Path == "/refund")), () => box.Log);
        Assert.Single(provider.Asked, x => x.Path == "/refund");
        await Until.TrueAsync(
            async () => await db.OneAsync("SELECT coalesce(provider_reference,'') FROM order_refund") == "43",
            () => box.Log
        );
        var notice = FakePaystack.Event(
            "refund.processed",
            $$"""{"transaction_reference":"{{reference}}","amount":6890,"currency":"GHS","id":43}"""
        );
        using var webhook = new HttpRequestMessage(HttpMethod.Post, "/api/webhooks/paystack")
        {
            Content = new ByteArrayContent(notice.Body),
        };
        webhook.Headers.Add(notice.Header, notice.Value);
        Assert.Equal(HttpStatusCode.OK, (await box.Http.SendAsync(webhook)).StatusCode);
        Assert.Equal("processed", await db.OneAsync("SELECT status FROM order_refund"));
        Assert.Equal("refunded", await db.OneAsync($"SELECT status FROM online_order WHERE id='{order}'"));
        Assert.Equal(
            "1",
            await db.OneAsync($"SELECT count(*) FROM audit_log WHERE command='order.refund' AND entity_id='{order}'")
        );
        Assert.Equal(
            "0",
            await db.OneAsync(
                $"SELECT count(*) FROM order_refund r JOIN order_payment p ON p.id=r.order_payment_id WHERE p.order_id='{order}' AND r.org_id<>p.org_id"
            )
        );
        Assert.Equal("0", await db.OneAsync($"SELECT sum(quantity_thousandths) FROM stock_movement WHERE order_id='{order}'"));
        Assert.Equal(
            "1",
            await db.OneAsync(
                $"SELECT count(*) FROM order_refund r JOIN order_payment p ON p.id=r.order_payment_id WHERE p.order_id='{order}'"
            )
        );
        Assert.Equal("0", await db.OneAsync("SELECT sum(amount) FROM journal_line"));
        Assert.Equal(
            "0",
            await db.OneAsync(
                "SELECT count(*) FROM (SELECT account_id FROM journal_line GROUP BY account_id HAVING sum(amount)<>0) outstanding"
            )
        );
        Assert.Equal(
            "1",
            await db.OneAsync(
                $"SELECT count(*) FROM journal_entry reversal JOIN journal_entry original ON original.id=reversal.reverses_id WHERE original.source='order' AND original.source_id='{order}' AND reversal.org_id=original.org_id"
            )
        );
        Assert.Equal(
            "0",
            await db.OneAsync(
                $"SELECT count(*) FROM ((SELECT tax FROM order_report_line WHERE order_id='{order}' AND kind='sale') EXCEPT (SELECT tax FROM order_report_line WHERE order_id='{order}' AND kind='refund')) missing"
            )
        );
        Assert.Equal(
            "1",
            await db.OneAsync(
                $"SELECT count(*) FROM fiscal_doc WHERE order_refund_id IN (SELECT r.id FROM order_refund r JOIN order_payment p ON p.id=r.order_payment_id WHERE p.order_id='{order}')"
            )
        );
        var beforeFeed = await db.OneAsync("SELECT count(*) FROM store_change WHERE entity='fiscal-doc'");
        using var sdc = new FakeSdc();
        await box.KillAsync();
        box.Sdc = sdc.Address;
        await box.StartAsync();
        await Until.TrueAsync(
            async () => await db.OneAsync("SELECT count(*) FROM fiscal_doc WHERE status='accepted'") == "2",
            () => box.Log,
            60
        );
        Assert.Equal(beforeFeed, await db.OneAsync("SELECT count(*) FROM store_change WHERE entity='fiscal-doc'"));
    }
}
