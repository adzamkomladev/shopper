using Shopper.Contracts;
using Shopper.Sync;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

public sealed class ManagementOrderTests
{
    [Fact]
    public async Task Paid_order_follows_each_fulfilment_step_and_changed_branch_scope_blocks_old_draft()
    {
        await using var database = await Database.EmptyAsync();
        var orders = await OnlineOrders.OpenAsync(database);
        var order = await orders.PlaceAsync(TimeSpan.FromHours(2), (OnlineOrders.Water, 1000));
        await database.RunAsync($"UPDATE online_order SET status='paid' WHERE id='{order}'");
        await using var box = await Box.StartAsync(database);
        using var client = new ShopClient(box.Address, new ServerTrust(null));
        var owner = await client.ManageAsync("ama@makola.test", "makola-owner", "");
        async Task<DeskRow> Row() =>
            Assert.Single((await client.DeskAsync("orders", "", "", 0, owner.Token)).Rows, row => row.Id == order.ToString());
        var first = await Row();
        Assert.Contains(first.Actions, action => action.Key == "accept");
        await database.RunAsync(
            """
            WITH other AS (INSERT INTO branch(org_id,store_id,name,code) SELECT org_id,store_id,'Kaneshie','BR02' FROM branch RETURNING id,org_id)
            INSERT INTO member_branch(org_id,member_id,branch_id)
            SELECT m.org_id,m.id,other.id FROM other JOIN member m ON m.org_id=other.org_id
            JOIN "user" u ON u.org_id=m.org_id AND u.id=m.user_id WHERE u.email='ama@makola.test'
            """
        );
        Assert.DoesNotContain((await client.DeskAsync("orders", "", "", 0, owner.Token)).Rows, row => row.Id == order.ToString());
        await Assert.ThrowsAsync<ServerRefused>(() =>
            client.SubmitAsync(
                new DeskEdit("orders", "accept", Guid.CreateVersion7(), first.Id, first.Version, new()),
                owner.Token
            )
        );
        Assert.Equal("paid", await orders.StatusAsync(order));
        await database.RunAsync("DELETE FROM member_branch");
        foreach (
            var (action, status) in new[]
            {
                ("accept", "accepted"),
                ("pick", "picking"),
                ("ready", "ready"),
                ("complete", "completed"),
            }
        )
        {
            var row = await Row();
            Assert.Contains(row.Actions, item => item.Key == action);
            var request = new DeskEdit("orders", action, Guid.CreateVersion7(), row.Id, row.Version, new());
            await client.SubmitAsync(request, owner.Token);
            await client.SubmitAsync(request, owner.Token);
            Assert.Equal(status, await orders.StatusAsync(order));
        }
        Assert.Equal(
            "1",
            await database.OneAsync(
                $"SELECT count(*) FROM online_order_pick WHERE order_id='{order}' AND outcome='picked' AND picked_thousandths=1000"
            )
        );
        Assert.Equal("4", await database.OneAsync($"SELECT count(*) FROM online_order_event WHERE order_id='{order}'"));
    }

    [Fact]
    public async Task Order_fulfiller_can_see_delivery_phone_landmark_and_units_to_prepare_the_order()
    {
        await using var database = await Database.EmptyAsync();
        var orders = await OnlineOrders.OpenAsync(database);
        var order = await orders.PlaceAsync(TimeSpan.FromHours(2), (OnlineOrders.Water, 1000));
        await database.RunAsync(
            $$"""
            UPDATE online_order SET status='paid',fulfilment='delivery',customer_phone='0241234567',
              delivery_address='{"line1":"10 Market Lane","area":"Osu","city":"Accra","landmark":"Blue kiosk"}' WHERE id='{{order}}';
            UPDATE online_order_line SET payload='{"name":"Voltic water","baseUnit":"each"}' WHERE order_id='{{order}}';
            """
        );
        await using var box = await Box.StartAsync(database);
        using var client = new ShopClient(box.Address, new ServerTrust(null));
        var owner = await client.ManageAsync("ama@makola.test", "makola-owner", "");
        var row = Assert.Single((await client.DeskAsync("orders", "", "", 0, owner.Token)).Rows, item =>
            item.Id == order.ToString()
        );
        Assert.Contains("0241234567", row.Detail);
        Assert.Contains("Blue kiosk", row.Detail);
        Assert.Contains("each", row.Detail);
        Assert.Contains("Voltic water", row.Detail);
    }
}
