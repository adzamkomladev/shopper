using Shopper.Domain;
using Shopper.Persistence.Commands;
using Shopper.Tests.Support;

namespace Shopper.Tests.Server;

/// <summary>A previous engine may still be running an order when the new worker first sees the shop.</summary>
public sealed class WorkflowOwnershipTests
{
    [Fact]
    public async Task Starting_an_order_reserves_the_business_key_before_the_worker_picks_it_up()
    {
        await using var db = await Database.EmptyAsync();
        var orders = await OnlineOrders.OpenAsync(db);
        await orders.StockAsync(OnlineOrders.Water, 1_000);
        var order = await orders.PlaceAsync(TimeSpan.FromMinutes(10), (OnlineOrders.Water, 1_000));
        await orders.Holds.HoldAsync(orders.Context, order, default);
        Assert.Equal(
            ["online-order|runwick"],
            await db.RowsAsync($"SELECT type || '|' || engine FROM workflow_run WHERE instance_id='{order}'")
        );
        Assert.Single(orders.Shop.Outbox.Jobs.OfType<OrderMoved>());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_previous_engine_keeps_its_order_and_checkpoint(bool timer)
    {
        await using var db = await Database.EmptyAsync();
        var orders = await OnlineOrders.OpenAsync(db);
        await orders.StockAsync(OnlineOrders.Water, 1_000);
        var order = await orders.PlaceAsync(TimeSpan.FromMinutes(10), (OnlineOrders.Water, 1_000));
        await db.RunAsync(
            $"""
            INSERT INTO workflow_run (org_id, instance_id, business_key, type, current_step, status)
            VALUES ('{orders.Context.OrgId}','{order}','{order}','online-order','legacy','waiting')
            """
        );
        var refusal = await Assert.ThrowsAsync<RuleException>(() =>
            timer
                ? (Task)orders.Holds.WaitAsync(orders.Context, order, default)
                : orders.Holds.HoldAsync(orders.Context, order, default)
        );
        Assert.Equal("workflow_exists", refusal.Code);
        Assert.Empty(orders.Shop.Outbox.Jobs.OfType<OrderMoved>());
        Assert.Empty(await orders.HeldAsync(order));
        Assert.Equal("legacy", await db.OneAsync($"SELECT current_step FROM workflow_run WHERE instance_id='{order}'"));
        Assert.Equal("0", await db.OneAsync($"SELECT count(*) FROM workflow_step WHERE instance_id='{order}'"));
    }
}
