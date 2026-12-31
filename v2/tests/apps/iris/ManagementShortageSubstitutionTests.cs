using Shopper.Contracts;
using Shopper.Sync;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

public sealed class ManagementShortageSubstitutionTests
{
    [Fact]
    public async Task Substitute_checks_current_stock_at_ready_and_charges_no_more_than_the_missing_goods()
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
        Assert.Contains(row.Actions, a => a.Key == "record");
        var record = new DeskEdit(
            "orders",
            "record",
            Guid.CreateVersion7(),
            row.Id,
            row.Version,
            new()
            {
                ["line"] = line,
                ["picked"] = "1",
                ["sku"] = "COWBELL-400",
                ["quantity"] = "1",
            }
        );
        await client.SubmitAsync(record, owner.Token);
        var product = await shop.ProductAsync("COWBELL-400");
        var stock = long.Parse(
            await db.OneAsync(
                $"SELECT sum(quantity_thousandths) FROM stock_movement WHERE product_id='{product}' AND branch_id='{shop.Branch}'"
            )
        );
        await db.RunAsync(
            $"INSERT INTO stock_movement(org_id,branch_id,product_id,reason,quantity_thousandths) VALUES ('{shop.Context.OrgId}','{shop.Branch}','{product}','adjustment',{-stock})"
        );
        var ready = await Row();
        DeskEdit Finish() => new("orders", "ready", Guid.CreateVersion7(), ready.Id, ready.Version, new());
        await Assert.ThrowsAsync<ServerRefused>(() => client.SubmitAsync(Finish(), owner.Token));
        Assert.Equal("picking", await db.OneAsync($"SELECT status FROM online_order WHERE id='{order}'"));
        Assert.Equal("0", await db.OneAsync($"SELECT count(*) FROM online_order_adjustment WHERE order_id='{order}'"));
        await db.RunAsync(
            $"INSERT INTO stock_movement(org_id,branch_id,product_id,reason,quantity_thousandths) VALUES ('{shop.Context.OrgId}','{shop.Branch}','{product}','adjustment',{stock})"
        );
        var finish = Finish();
        await client.SubmitAsync(finish, owner.Token);
        await client.SubmitAsync(finish, owner.Token);
        Assert.Equal(
            "1378000|1229000|149000",
            await db.OneAsync(
                $"SELECT concat_ws('|',before_gross,after_gross,refund_amount) FROM online_order_adjustment WHERE order_id='{order}'"
            )
        );
        Assert.Equal(
            "-1000|-1000",
            await db.OneAsync(
                $"SELECT concat_ws('|',sum(m.quantity_thousandths) FILTER(WHERE p.sku='MILO-400'),sum(m.quantity_thousandths) FILTER(WHERE p.sku='COWBELL-400')) FROM stock_movement m JOIN product p ON p.id=m.product_id WHERE m.order_id='{order}'"
            )
        );
        Assert.Equal(
            "1|1",
            await db.OneAsync(
                $"SELECT concat_ws('|',count(*) FILTER(WHERE adjustment_credit_id IS NOT NULL),count(*) FILTER(WHERE adjustment_invoice_id IS NOT NULL)) FROM fiscal_doc WHERE adjustment_credit_id IN (SELECT id FROM online_order_adjustment WHERE order_id='{order}') OR adjustment_invoice_id IN (SELECT id FROM online_order_adjustment WHERE order_id='{order}')"
            )
        );
        Assert.Equal("0", await db.OneAsync("SELECT sum(amount) FROM journal_line"));
        var view = (await shop.ViewAsync(order, basket.Key))!;
        Assert.Equal(1229000, view.Total);
        Assert.Contains(view.Lines, l => l.Name.Contains("Cowbell") && l.Quantity == 1000 && l.Gross == 540000);
    }
}
