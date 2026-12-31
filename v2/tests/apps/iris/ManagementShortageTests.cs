using System.Net;
using Shopper.Contracts;
using Shopper.Sync;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

public sealed class ManagementShortageTests
{
    [Theory]
    [InlineData("1", false)]
    [InlineData("0", true)]
    public async Task Paid_order_partial_pick_reconciles_every_record_and_total_shortage_cannot_be_readied(
        string picked,
        bool total
    )
    {
        await using var db = await Database.EmptyAsync();
        var shop = await OnlineShop.OpenAsync(db);
        var basket = await shop.BasketAsync(("MILO-400", 2000));
        var order = await shop.PlaceAsync(basket);
        using var provider = new FakePaystack();
        HostedCheckout.Initialize(provider);
        var nextRefund = 42;
        provider.Answers["/refund"] = () =>
            (200, $"{{\"status\":true,\"data\":{{\"status\":\"pending\",\"id\":{Interlocked.Increment(ref nextRefund)}}}}}");
        await using var box = await Box.StartAsync(db, provider.Address);
        await SignupTests.EnableAsync(box, provider);
        await using var aster = await box.StartSiblingAsync("aster");
        using var guest = new Browser(aster.Address);
        await guest.PostAsync($"/shop/makola/orders/{order}/pay", new { key = basket.Key, method = "card" });
        var reference = (string)Assert.Single(provider.Asked, x => x.Path == "/transaction/initialize").Body!["reference"]!;
        HostedCheckout.Verify(provider, reference, 13780);
        await HostedCheckout.NotifyAsync(box, reference, 13780);
        Assert.Equal("paid", await db.OneAsync($"SELECT status FROM online_order WHERE id='{order}'"));
        var originalView = (await shop.ViewAsync(order, basket.Key))!;
        var line = await db.OneAsync($"SELECT id FROM online_order_line WHERE order_id='{order}' AND product_id IS NOT NULL");
        using var client = new ShopClient(box.Address, new ServerTrust(null));
        var owner = await client.ManageAsync("ama@makola.test", "makola-owner", "makola");
        async Task<DeskRow> Row() =>
            Assert.Single((await client.DeskAsync("orders", "", "", 0, owner.Token)).Rows, r => r.Id == order.ToString());
        foreach (var action in new[] { "accept", "pick" })
        {
            var current = await Row();
            await client.SubmitAsync(
                new DeskEdit("orders", action, Guid.CreateVersion7(), current.Id, current.Version, new()),
                owner.Token
            );
        }
        var row = await Row();
        var record = Assert.Single(row.Actions, a => a.Key == "record");
        Assert.Contains(record.Fields, f => f.Key == "line" && f.Options!.Any(o => o.Value == line));
        DeskEdit Pick(string quantity) =>
            new(
                "orders",
                "record",
                Guid.CreateVersion7(),
                row.Id,
                row.Version,
                new()
                {
                    ["line"] = line,
                    ["picked"] = quantity,
                    ["sku"] = "",
                    ["quantity"] = "",
                }
            );
        await db.RunAsync(
            "DELETE FROM role_permission WHERE role_id IN (SELECT m.role_id FROM member m JOIN \"user\" u ON u.id=m.user_id WHERE u.email='efua@makola.test') AND permission_id=(SELECT id FROM permission WHERE code='order.fulfil')"
        );
        var cashier = await client.ManageAsync("efua@makola.test", "makola-cashier", "makola");
        await Assert.ThrowsAsync<ServerRefused>(() => client.SubmitAsync(Pick(picked), cashier.Token));
        await Assert.ThrowsAsync<ServerRefused>(() => client.SubmitAsync(Pick("2.001"), owner.Token));
        await Assert.ThrowsAsync<ServerRefused>(() => client.SubmitAsync(Pick("-1"), owner.Token));
        Assert.Equal("0", await db.OneAsync($"SELECT count(*) FROM online_order_pick WHERE order_id='{order}'"));
        var request = Pick(picked);
        await client.SubmitAsync(request, owner.Token);
        await client.SubmitAsync(request, owner.Token);
        await Assert.ThrowsAsync<ServerRefused>(() => client.SubmitAsync(Pick("2"), owner.Token));
        Assert.Equal(
            total ? "0" : "1000",
            await db.OneAsync($"SELECT picked_thousandths FROM online_order_pick WHERE order_id='{order}' AND line_id='{line}'")
        );
        var ready = await Row();
        var finish = new DeskEdit("orders", "ready", Guid.CreateVersion7(), ready.Id, ready.Version, new());
        if (total)
        {
            await Assert.ThrowsAsync<ServerRefused>(() => client.SubmitAsync(finish, owner.Token));
            Assert.Equal("picking", await db.OneAsync($"SELECT status FROM online_order WHERE id='{order}'"));
            Assert.Equal("0", await db.OneAsync($"SELECT count(*) FROM online_order_adjustment WHERE order_id='{order}'"));
            return;
        }
        await client.SubmitAsync(finish, owner.Token);
        await client.SubmitAsync(finish, owner.Token);
        Assert.Equal(
            "ready|689000",
            await db.OneAsync($"SELECT concat_ws('|',status,fulfilled_gross) FROM online_order WHERE id='{order}'")
        );
        Assert.Equal(
            "1378000|689000|689000",
            await db.OneAsync(
                $"SELECT concat_ws('|',before_gross,after_gross,refund_amount) FROM online_order_adjustment WHERE order_id='{order}'"
            )
        );
        Assert.Equal(
            "-1000",
            await db.OneAsync($"SELECT sum(quantity_thousandths) FROM stock_movement WHERE order_id='{order}'")
        );
        Assert.Equal(
            "1",
            await db.OneAsync(
                $"SELECT count(*) FROM fiscal_doc WHERE adjustment_credit_id IN (SELECT id FROM online_order_adjustment WHERE order_id='{order}') AND kind='credit_note'"
            )
        );
        Assert.Equal(
            "1",
            await db.OneAsync(
                $"SELECT count(*) FROM order_report_line WHERE order_id='{order}' AND source='adjustment' AND kind='refund' AND (tax->>'gross')::bigint=689000"
            )
        );
        Assert.Equal("0", await db.OneAsync("SELECT sum(amount) FROM journal_line"));
        Assert.Equal(
            "1",
            await db.OneAsync(
                $"SELECT count(*) FROM order_refund r JOIN order_payment p ON p.id=r.order_payment_id WHERE p.order_id='{order}' AND r.reason='short_pick' AND r.amount=689000"
            )
        );
        await Until.TrueAsync(() => Task.FromResult(provider.Asked.Any(x => x.Path == "/refund")), () => box.Log);
        Assert.Single(provider.Asked, x => x.Path == "/refund");
        await Until.TrueAsync(
            async () =>
                await db.OneAsync("SELECT coalesce(provider_reference,'') FROM order_refund WHERE reason='short_pick'") == "43",
            () => box.Log
        );
        var view = (await shop.ViewAsync(order, basket.Key))!;
        Assert.Equal(689000, view.Total);
        Assert.Equal(1000, Assert.Single(view.Lines).Quantity);
        var creditedTax = long.Parse(
            await db.OneAsync(
                $"SELECT ((tax->>'vat')::bigint+(tax->>'nhil')::bigint+(tax->>'getfund')::bigint+(tax->>'covid')::bigint) FROM order_report_line WHERE order_id='{order}' AND source='adjustment' AND kind='refund'"
            )
        );
        Assert.Equal(originalView.Tax - creditedTax, view.Tax);
        async Task Notify(int id)
        {
            var notice = FakePaystack.Event(
                "refund.processed",
                $$"""{"transaction_reference":"{{reference}}","amount":6890,"currency":"GHS","id":{{id}}}"""
            );
            using var webhook = new HttpRequestMessage(HttpMethod.Post, "/api/webhooks/paystack")
            {
                Content = new ByteArrayContent(notice.Body),
            };
            webhook.Headers.Add(notice.Header, notice.Value);
            Assert.Equal(HttpStatusCode.OK, (await box.Http.SendAsync(webhook)).StatusCode);
        }
        await Notify(43);
        Assert.Equal("ready", await db.OneAsync($"SELECT status FROM online_order WHERE id='{order}'"));
        var afterReady = await Row();
        var cancel = new DeskEdit("orders", "cancel", Guid.CreateVersion7(), afterReady.Id, afterReady.Version, new());
        await client.SubmitAsync(cancel, owner.Token);
        await client.SubmitAsync(cancel, owner.Token);
        await Until.TrueAsync(
            async () => await db.OneAsync("SELECT count(*) FROM order_refund WHERE provider_reference='44'") == "1",
            () => box.Log
        );
        await Notify(43);
        Assert.Equal("requested", await db.OneAsync("SELECT status FROM order_refund WHERE provider_reference='44'"));
        await Notify(44);
        Assert.Equal(
            "2|1378000",
            await db.OneAsync(
                $"SELECT concat_ws('|',count(*),sum(r.amount)) FROM order_refund r JOIN order_payment p ON p.id=r.order_payment_id WHERE p.order_id='{order}' AND r.status='processed'"
            )
        );
        Assert.Equal("0", await db.OneAsync($"SELECT sum(quantity_thousandths) FROM stock_movement WHERE order_id='{order}'"));
        Assert.Equal("0", await db.OneAsync("SELECT sum(amount) FROM journal_line"));
    }
}
