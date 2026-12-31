using Shopper.Application.Catalogue;
using Shopper.Contracts;
using Shopper.Sync;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

public sealed class ManagementShortageWeightTests
{
    [Fact]
    public async Task Entire_weighed_line_shortage_refunds_whole_pesewas_and_remaining_order_can_be_cancelled()
    {
        await using var db = await Database.EmptyAsync();
        var shop = await OnlineShop.OpenAsync(db);
        await new Prices(shop.Shop.Commands).SetAsync(
            shop.Context,
            await shop.ProductAsync("TOMATO"),
            new SetPriceRequest(123400, "Weighted test"),
            default
        );
        var basket = await shop.BasketAsync(("TOMATO", 501), ("MILO-400", 1000));
        var order = await shop.PlaceAsync(basket);
        Assert.Equal(
            "61823",
            await db.OneAsync(
                $"SELECT gross FROM online_order_line WHERE order_id='{order}' AND product_id=(SELECT id FROM product WHERE sku='TOMATO')"
            )
        );
        using var provider = new FakePaystack();
        HostedCheckout.Initialize(provider);
        var next = 42;
        provider.Answers["/refund"] = () =>
            (200, $"{{\"status\":true,\"data\":{{\"status\":\"pending\",\"id\":{Interlocked.Increment(ref next)}}}}}");
        await using var box = await Box.StartAsync(db, provider.Address);
        await SignupTests.EnableAsync(box, provider);
        await using var aster = await box.StartSiblingAsync("aster");
        using var guest = new Browser(aster.Address);
        await guest.PostAsync($"/shop/makola/orders/{order}/pay", new { key = basket.Key, method = "card" });
        var reference = (string)Assert.Single(provider.Asked, x => x.Path == "/transaction/initialize").Body!["reference"]!;
        HostedCheckout.Verify(provider, reference, 7508);
        await HostedCheckout.NotifyAsync(box, reference, 7508);
        var line = await db.OneAsync(
            $"SELECT id FROM online_order_line WHERE order_id='{order}' AND product_id=(SELECT id FROM product WHERE sku='TOMATO')"
        );
        using var client = new ShopClient(box.Address, new ServerTrust(null));
        var owner = await client.ManageAsync("ama@makola.test", "makola-owner", "makola");
        async Task<DeskRow> Row() =>
            Assert.Single((await client.DeskAsync("orders", "", "", 0, owner.Token)).Rows, r => r.Id == order.ToString());
        foreach (var action in new[] { "accept", "pick" })
        {
            var row = await Row();
            await client.SubmitAsync(
                new DeskEdit("orders", action, Guid.CreateVersion7(), row.Id, row.Version, new()),
                owner.Token
            );
        }
        Assert.Equal(
            "750800",
            await db.OneAsync(
                "SELECT coalesce(sum(l.amount),0) FROM journal_line l JOIN ledger_account a ON a.id=l.account_id WHERE a.system_key='card_clearing'"
            )
        );
        var picking = await Row();
        await client.SubmitAsync(
            new DeskEdit(
                "orders",
                "record",
                Guid.CreateVersion7(),
                picking.Id,
                picking.Version,
                new()
                {
                    ["line"] = line,
                    ["picked"] = "0",
                    ["sku"] = "",
                    ["quantity"] = "",
                }
            ),
            owner.Token
        );
        var ready = await Row();
        var finish = new DeskEdit("orders", "ready", Guid.CreateVersion7(), ready.Id, ready.Version, new());
        await client.SubmitAsync(finish, owner.Token);
        await client.SubmitAsync(finish, owner.Token);
        Assert.Equal(
            "750823|689000|61823",
            await db.OneAsync(
                $"SELECT concat_ws('|',before_gross,after_gross,refund_amount) FROM online_order_adjustment WHERE order_id='{order}'"
            )
        );
        Assert.Equal(
            "61823",
            await db.OneAsync(
                $"SELECT (tax->>'gross')::bigint FROM order_report_line WHERE order_id='{order}' AND source='adjustment' AND kind='refund'"
            )
        );
        Assert.Equal(
            "1",
            await db.OneAsync(
                $"SELECT count(*) FROM fiscal_doc WHERE adjustment_credit_id IN (SELECT id FROM online_order_adjustment WHERE order_id='{order}') AND kind='credit_note'"
            )
        );
        Assert.Equal("0", await db.OneAsync("SELECT sum(amount) FROM journal_line"));
        Assert.Equal("61800", await db.OneAsync("SELECT amount FROM order_refund WHERE reason='short_pick'"));
        Assert.Equal(
            "1",
            await db.OneAsync(
                $"SELECT count(*) FROM order_report_line r JOIN online_order_line l ON l.order_id=r.order_id AND l.id='{line}' WHERE r.order_id='{order}' AND r.source='adjustment' AND r.kind='refund' AND r.tax=l.payload->'tax'"
            )
        );
        Assert.Equal(
            "689000|0",
            await db.OneAsync(
                "SELECT concat_ws('|',coalesce(sum(l.amount) FILTER(WHERE a.system_key='card_clearing'),0),coalesce(sum(l.amount) FILTER(WHERE a.system_key='rounding'),0)) FROM journal_line l JOIN ledger_account a ON a.id=l.account_id"
            )
        );
        var kept = await Row();
        await client.SubmitAsync(
            new DeskEdit("orders", "cancel", Guid.CreateVersion7(), kept.Id, kept.Version, new()),
            owner.Token
        );
        Assert.Equal(
            "750800",
            await db.OneAsync(
                $"SELECT sum(r.amount) FROM order_refund r JOIN order_payment p ON p.id=r.order_payment_id WHERE p.order_id='{order}'"
            )
        );
        Assert.Equal("0", await db.OneAsync("SELECT sum(amount) FROM journal_line"));
        Assert.Equal(
            "0",
            await db.OneAsync(
                "SELECT count(*) FROM (SELECT account_id FROM journal_line GROUP BY account_id HAVING sum(amount)<>0) outstanding"
            )
        );
        Assert.Equal("0", await db.OneAsync($"SELECT sum(quantity_thousandths) FROM stock_movement WHERE order_id='{order}'"));
    }
}
