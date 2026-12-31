using Shopper.Application.Orders;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

/// <summary>An unpaid order's wait, through the real engine: it ends on time, once, whatever happens to the box.</summary>
public sealed class OrderFlowTests
{
    private const string Runs =
        "SELECT concat_ws('|', business_key, current_step, status) FROM workflow_run WHERE type = 'online-order'";

    [Fact]
    public async Task A_hold_that_runs_out_while_the_box_is_off_is_released_once_when_it_starts_again()
    {
        await using var database = await Database.EmptyAsync();
        var orders = await OnlineOrders.OpenAsync(database);
        await orders.StockAsync(OnlineOrders.Water, 1_000);
        await using var box = await Box.StartAsync(database);
        var order = await orders.PlaceAsync(TimeSpan.FromSeconds(8), (OnlineOrders.Water, 1_000));
        using var paystack = new FakePaystack();
        await using (var worker = await MomoWorker.StartAsync(database, paystack))
        {
            await new OrderHolds(worker.Commands, database.Source).HoldAsync(orders.Context, order, default);
            await Until.TrueAsync(async () => (await database.RowsAsync(Runs)).Contains($"{order}|held|waiting"), () => box.Log);
        }
        await box.KillAsync();
        Assert.Equal("placed", await orders.StatusAsync(order));
        await Until.TrueAsync(async () => await database.OneAsync("SELECT hold_expires_at < now() FROM online_order") == "True");
        Assert.Equal(["VOLTIC-500|1000"], await orders.HeldAsync(order));

        await box.StartAsync();
        await Until.TrueAsync(async () => await orders.StatusAsync(order) == "expired", () => box.Log, 60);

        Assert.Equal(["VOLTIC-500|1000|expired"], await orders.HeldAsync(order));
        Assert.Equal([$"{order}|expired|completed"], await database.RowsAsync(Runs));
        Assert.Equal("1", await orders.AuditsAsync("order.expired"));
        Assert.Equal("1", await database.OneAsync("SELECT count(*) FROM online_order_event WHERE status = 'expired'"));
    }

    [Fact]
    public async Task Cancelling_wakes_the_wait_and_ends_it_without_an_expiry()
    {
        await using var database = await Database.EmptyAsync();
        var orders = await OnlineOrders.OpenAsync(database);
        await orders.StockAsync(OnlineOrders.Water, 1_000);
        var order = await orders.PlaceAsync(TimeSpan.FromMinutes(30), (OnlineOrders.Water, 1_000));
        using var paystack = new FakePaystack();
        await using var worker = await MomoWorker.StartAsync(database, paystack);
        var holds = new OrderHolds(worker.Commands, database.Source);
        await holds.HoldAsync(orders.Context, order, default);
        await Until.TrueAsync(async () => (await database.RowsAsync(Runs)).Contains($"{order}|held|waiting"));

        await holds.CancelAsync(orders.Context, order, default);

        await Until.TrueAsync(async () => (await database.RowsAsync(Runs)).Contains($"{order}|ended|completed"));
        Assert.Equal(["VOLTIC-500|1000|cancelled"], await orders.HeldAsync(order));
        Assert.Equal("0", await orders.AuditsAsync("order.expired"));
    }

    [Fact]
    public async Task An_early_expiry_does_not_consume_the_hold_or_its_final_checkpoint()
    {
        await using var database = await Database.EmptyAsync();
        var orders = await OnlineOrders.OpenAsync(database);
        await orders.StockAsync(OnlineOrders.Water, 1_000);
        var order = await orders.PlaceAsync(TimeSpan.FromMinutes(30), (OnlineOrders.Water, 1_000));
        await orders.Holds.HoldAsync(orders.Context, order, default);

        Assert.Equal("placed", await orders.Holds.ExpireAsync(orders.Context, order, default));
        Assert.Equal(["VOLTIC-500|1000"], await orders.HeldAsync(order));
        Assert.Equal("0", await orders.AuditsAsync("order.expired"));
        await database.RunAsync("UPDATE online_order SET hold_expires_at = now() - interval '1 minute'");
        Assert.Equal("expired", await orders.Holds.ExpireAsync(orders.Context, order, default));
        Assert.Equal(["VOLTIC-500|1000|expired"], await orders.HeldAsync(order));
    }

    [Fact]
    public async Task A_payment_that_lands_first_keeps_the_order_when_its_wait_runs_out()
    {
        await using var database = await Database.EmptyAsync();
        var orders = await OnlineOrders.OpenAsync(database);
        await orders.StockAsync(OnlineOrders.Water, 1_000);
        var order = await orders.PlaceAsync(TimeSpan.FromMinutes(30), (OnlineOrders.Water, 1_000));
        await orders.Holds.HoldAsync(orders.Context, order, default);
        await database.RunAsync("UPDATE online_order SET status = 'paid'");

        Assert.Equal("paid", await orders.Holds.ExpireAsync(orders.Context, order, default));
        Assert.Equal("paid", await orders.Holds.ExpireAsync(orders.Context, order, default));

        Assert.Equal(["VOLTIC-500|1000"], await orders.HeldAsync(order));
        Assert.Equal("0", await orders.AuditsAsync("order.expired"));
        Assert.Equal("1", await orders.AuditsAsync("order.ended"));
    }
}
