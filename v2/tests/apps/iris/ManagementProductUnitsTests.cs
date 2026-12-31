using Shopper.Contracts;
using Shopper.Sync;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

public sealed class ManagementProductUnitsTests
{
    [Fact]
    public async Task Product_units_include_online_and_till_sales_and_show_returns_without_crossing_branch_or_day()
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
        await using var till = await TestTill.EnrolAsync(box, db, shop.Shop);
        var cashier = await till.ReadyAsync();
        await till.SellAsync(cashier, "6034000120024", 700000);
        await till.Till.SyncOnceAsync();
        Assert.Equal("1", await db.OneAsync("SELECT count(*) FROM sale"));
        using var client = new ShopClient(box.Address, new ServerTrust(null));
        var owner = await client.ManageAsync("ama@makola.test", "makola-owner", "makola");
        async Task<DeskRow> Product() => Assert.Single((await client.DeskAsync("products", "MILO-400", "", 0, owner.Token)).Rows);
        var row = await Product();
        Assert.Equal("2 each", row.Amount);
        var orderRow = Assert.Single((await client.DeskAsync("orders", "", "", 0, owner.Token)).Rows, x =>
            x.Id == order.ToString()
        );
        await client.SubmitAsync(
            new DeskEdit("orders", "decline", Guid.CreateVersion7(), orderRow.Id, orderRow.Version, new()),
            owner.Token
        );
        row = await Product();
        Assert.Equal("2 each", row.Amount);
        Assert.Contains("1 returned", row.Detail, StringComparison.OrdinalIgnoreCase);
        var yesterday = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-1).ToString("yyyy-MM-dd");
        Assert.Empty((await client.DeskAsync("products", "MILO-400", yesterday, 0, owner.Token)).Rows);
        await db.RunAsync(
            """
            WITH other AS (INSERT INTO branch(org_id,store_id,name,code) SELECT org_id,store_id,'Kaneshie','BR02' FROM branch RETURNING id,org_id)
            INSERT INTO member_branch(org_id,member_id,branch_id)
            SELECT m.org_id,m.id,other.id FROM other JOIN member m ON m.org_id=other.org_id
            JOIN "user" u ON u.org_id=m.org_id AND u.id=m.user_id WHERE u.email='ama@makola.test'
            """
        );
        Assert.Empty((await client.DeskAsync("products", "MILO-400", "", 0, owner.Token)).Rows);
    }

    [Fact]
    public async Task Shortage_and_substitution_are_visible_as_separate_product_units()
    {
        await using var db = await Database.EmptyAsync();
        var shop = await OnlineShop.OpenAsync(db);
        var basket = await shop.BasketAsync(("MILO-400", 2000));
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
        HostedCheckout.Verify(provider, reference, 13780);
        await HostedCheckout.NotifyAsync(box, reference, 13780);
        var line = await db.OneAsync($"SELECT id FROM online_order_line WHERE order_id='{order}' AND product_id IS NOT NULL");
        using var client = new ShopClient(box.Address, new ServerTrust(null));
        var owner = await client.ManageAsync("ama@makola.test", "makola-owner", "makola");
        async Task<DeskRow> Order() =>
            Assert.Single((await client.DeskAsync("orders", "", "", 0, owner.Token)).Rows, x => x.Id == order.ToString());
        foreach (var action in new[] { "accept", "pick" })
        {
            var current = await Order();
            await client.SubmitAsync(
                new DeskEdit("orders", action, Guid.CreateVersion7(), current.Id, current.Version, new()),
                owner.Token
            );
        }
        var picking = await Order();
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
                    ["picked"] = "1",
                    ["sku"] = "COWBELL-400",
                    ["quantity"] = "1",
                }
            ),
            owner.Token
        );
        var ready = await Order();
        await client.SubmitAsync(
            new DeskEdit("orders", "ready", Guid.CreateVersion7(), ready.Id, ready.Version, new()),
            owner.Token
        );
        var milo = Assert.Single((await client.DeskAsync("products", "MILO-400", "", 0, owner.Token)).Rows);
        var cowbell = Assert.Single((await client.DeskAsync("products", "COWBELL-400", "", 0, owner.Token)).Rows);
        Assert.Equal("2 each", milo.Amount);
        Assert.Contains("1 returned", milo.Detail, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("1 each", cowbell.Amount);
    }
}
