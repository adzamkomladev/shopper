using Shopper.Application.Catalogue;
using Shopper.Contracts;
using Shopper.Sync;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

public sealed class ManagementShortageTextTests
{
    [Theory]
    [InlineData(123400, "0.250", 7508, "30900", "GH₵ 3.09")]
    [InlineData(100, "0.500", 6891, "0", "no extra cost")]
    public async Task Short_pick_text_describes_the_payable_refund(
        long price,
        string picked,
        int paid,
        string refund,
        string expected
    )
    {
        await using var db = await Database.EmptyAsync();
        var shop = await OnlineShop.OpenAsync(db);
        await new Prices(shop.Shop.Commands).SetAsync(
            shop.Context,
            await shop.ProductAsync("TOMATO"),
            new SetPriceRequest(price, "Weighted test"),
            default
        );
        var basket = await shop.BasketAsync(("TOMATO", 501), ("MILO-400", 1000));
        var order = await shop.PlaceAsync(basket);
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
        HostedCheckout.Verify(provider, reference, paid);
        await HostedCheckout.NotifyAsync(box, reference, paid);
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
                    ["picked"] = picked,
                    ["sku"] = "",
                    ["quantity"] = "",
                }
            ),
            owner.Token
        );
        var ready = await Row();
        await client.SubmitAsync(
            new DeskEdit("orders", "ready", Guid.CreateVersion7(), ready.Id, ready.Version, new()),
            owner.Token
        );
        await Until.TrueAsync(
            async () =>
                await db.OneAsync(
                    $"SELECT count(*) FROM online_order_event WHERE order_id='{order}' AND status='ready' AND notified_at IS NOT NULL"
                ) == "1",
            () => box.Log,
            30
        );
        Assert.Equal(
            refund,
            await db.OneAsync(
                $"SELECT coalesce(sum(r.amount),0) FROM order_refund r JOIN order_payment p ON p.id=r.order_payment_id WHERE p.order_id='{order}' AND r.reason='short_pick'"
            )
        );
        var text = provider
            .Asked.Where(x => x.Path == ShopAccountTests.Send)
            .Select(x => (string)x.Body!["message"]!)
            .Single(x => x.Contains("ready", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(expected, text, StringComparison.OrdinalIgnoreCase);
    }
}
