using Shopper.Contracts;
using Shopper.Sync;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

public sealed class ManagementDeliveryTests
{
    [Fact]
    public async Task Paid_delivery_reaches_handover_once_with_address_and_review_ownership()
    {
        await using var db = await Database.EmptyAsync();
        var shop = await OnlineShop.OpenAsync(db);
        var basket = await shop.BasketAsync(("MILO-400", 1000));
        var order = await shop.PlaceAsync(basket, "delivery");
        using var provider = new FakePaystack();
        HostedCheckout.Initialize(provider);
        await using var box = await Box.StartAsync(db, provider.Address);
        await SignupTests.EnableAsync(box, provider);
        await using var aster = await box.StartSiblingAsync("aster");
        using var guest = new Browser(aster.Address);
        var url = $"/shop/makola/orders/{order}";
        await guest.PostAsync($"{url}/pay", new { key = basket.Key, method = "card" });
        var reference = (string)Assert.Single(provider.Asked, x => x.Path == "/transaction/initialize").Body!["reference"]!;
        HostedCheckout.Verify(provider, reference, 8890);
        await HostedCheckout.NotifyAsync(box, reference, 8890);
        Assert.Equal("paid", await db.OneAsync($"SELECT status FROM online_order WHERE id='{order}'"));
        using var client = new ShopClient(box.Address, new ServerTrust(null));
        var owner = await client.ManageAsync("ama@makola.test", "makola-owner", "makola");
        foreach (
            var (action, status) in new[]
            {
                ("accept", "accepted"),
                ("pick", "picking"),
                ("ready", "ready"),
                ("dispatch", "out_for_delivery"),
                ("complete", "completed"),
            }
        )
        {
            var row = Assert.Single((await client.DeskAsync("orders", "", "", 0, owner.Token)).Rows, x =>
                x.Id == order.ToString()
            );
            Assert.Contains("12 Oxford Street", row.Detail);
            Assert.Contains("Osu", row.Detail);
            Assert.Contains(row.Actions, x => x.Key == action);
            var request = new DeskEdit("orders", action, Guid.CreateVersion7(), row.Id, row.Version, new());
            await client.SubmitAsync(request, owner.Token);
            await client.SubmitAsync(request, owner.Token);
            Assert.Equal(status, await db.OneAsync($"SELECT status FROM online_order WHERE id='{order}'"));
        }
        Assert.Equal(
            "1",
            await db.OneAsync($"SELECT count(*) FROM online_order_event WHERE order_id='{order}' AND status='completed'")
        );
        Assert.Equal(
            "1",
            await db.OneAsync($"SELECT count(*) FROM workflow_run WHERE type='order-review' AND business_key='review-{order}'")
        );
        Assert.Equal("1", await db.OneAsync("SELECT count(*) FROM journal_entry WHERE source='order'"));
        Assert.Equal("0", await db.OneAsync("SELECT sum(amount) FROM journal_line"));
    }
}
