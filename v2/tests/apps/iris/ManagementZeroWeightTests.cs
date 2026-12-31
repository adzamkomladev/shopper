using Shopper.Application.Catalogue;
using Shopper.Contracts;
using Shopper.Sync;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

public sealed class ManagementZeroWeightTests
{
    [Fact]
    public async Task A_positive_pick_that_rounds_to_zero_stays_picking_and_can_be_refunded_once()
    {
        await using var db = await Database.EmptyAsync();
        var shop = await OnlineShop.OpenAsync(db);
        await new Prices(shop.Shop.Commands).SetAsync(
            shop.Context,
            await shop.ProductAsync("TOMATO"),
            new SetPriceRequest(40000, "Weighted test"),
            default
        );
        var basket = await shop.BasketAsync(("TOMATO", 1000));
        var order = await shop.PlaceAsync(basket);
        using var provider = new FakePaystack();
        HostedCheckout.Initialize(provider);
        provider.Answers["/refund"] = () => (200, "{\"status\":true,\"data\":{\"status\":\"pending\",\"id\":42}}");
        await using var box = await Box.StartAsync(db, provider.Address);
        await SignupTests.EnableAsync(box, provider);
        await using var aster = await box.StartSiblingAsync("aster");
        using var guest = new Browser(aster.Address);
        await guest.PostAsync($"/shop/makola/orders/{order}/pay", new { key = basket.Key, method = "card" });
        var reference = (string)Assert.Single(provider.Asked, x => x.Path == "/transaction/initialize").Body!["reference"]!;
        HostedCheckout.Verify(provider, reference, 400);
        await HostedCheckout.NotifyAsync(box, reference, 400);
        var line = await db.OneAsync($"SELECT id FROM online_order_line WHERE order_id='{order}'");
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
                    ["picked"] = "0.001",
                    ["sku"] = "",
                    ["quantity"] = "",
                }
            ),
            owner.Token
        );
        var before = await db.OneAsync("SELECT count(*) FROM journal_entry");
        var ready = await Row();
        await Assert.ThrowsAsync<ServerRefused>(() =>
            client.SubmitAsync(
                new DeskEdit("orders", "ready", Guid.CreateVersion7(), ready.Id, ready.Version, new()),
                owner.Token
            )
        );
        Assert.Equal("picking", await db.OneAsync($"SELECT status FROM online_order WHERE id='{order}'"));
        Assert.Equal("0", await db.OneAsync($"SELECT count(*) FROM online_order_adjustment WHERE order_id='{order}'"));
        Assert.Equal("0", await db.OneAsync("SELECT count(*) FROM order_refund"));
        Assert.Equal(before, await db.OneAsync("SELECT count(*) FROM journal_entry"));
        var cancelled = await Row();
        var cancel = new DeskEdit("orders", "cancel", Guid.CreateVersion7(), cancelled.Id, cancelled.Version, new());
        await client.SubmitAsync(cancel, owner.Token);
        await client.SubmitAsync(cancel, owner.Token);
        Assert.Equal(
            "40000|1",
            await db.OneAsync(
                $"SELECT concat_ws('|',sum(r.amount),count(*)) FROM order_refund r JOIN order_payment p ON p.id=r.order_payment_id WHERE p.order_id='{order}'"
            )
        );
    }
}
