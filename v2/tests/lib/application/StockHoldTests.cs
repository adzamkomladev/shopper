using Shopper.Application.Orders;
using Shopper.Domain;
using Shopper.Persistence.Commands;
using Shopper.Tests.Support;

namespace Shopper.Tests.Server;

/// <summary>An unpaid order keeps its stock, all of it or none, and two orders never keep the same unit.</summary>
public sealed class StockHoldTests
{
    private static readonly TimeSpan HalfHour = TimeSpan.FromMinutes(30);

    [Fact]
    public async Task Two_orders_racing_for_the_last_unit_leave_one_holder_and_nothing_held_by_the_loser()
    {
        await using var database = await Database.EmptyAsync();
        var orders = await OnlineOrders.OpenAsync(database);
        await orders.StockAsync(OnlineOrders.Coke, 10_000);
        for (var round = 1; round <= 5; round++)
        {
            await orders.StockAsync(OnlineOrders.Water, 1_000);
            var one = await orders.PlaceAsync(HalfHour, (OnlineOrders.Coke, 1_000), (OnlineOrders.Water, 1_000));
            var two = await orders.PlaceAsync(HalfHour, (OnlineOrders.Coke, 1_000), (OnlineOrders.Water, 1_000));

            var answers = await Task.WhenAll(TryAsync(one), TryAsync(two));

            Assert.Equal(["STOCK_SHORT", "held"], answers.Order(StringComparer.Ordinal));
            var (winner, loser) = answers[0] == "held" ? (one, two) : (two, one);
            Assert.Equal(["COKE-500|1000", "VOLTIC-500|1000"], await orders.HeldAsync(winner));
            Assert.Empty(await orders.HeldAsync(loser));
            Assert.Equal($"{round}", await orders.AuditsAsync("order.hold"));
            Assert.Equal(round, orders.Shop.Outbox.Jobs.OfType<OrderMoved>().Count());
        }

        async Task<string> TryAsync(Guid order)
        {
            try
            {
                await orders.Holds.HoldAsync(orders.Context, order, default);
                return "held";
            }
            catch (RuleException refused)
            {
                return refused.Code;
            }
        }
    }

    [Fact]
    public async Task A_retry_finds_the_same_hold_and_repeated_lines_of_a_product_are_held_together()
    {
        await using var database = await Database.EmptyAsync();
        var orders = await OnlineOrders.OpenAsync(database);
        await orders.StockAsync(OnlineOrders.Water, 3_000);
        var order = await orders.PlaceAsync(HalfHour, (OnlineOrders.Water, 1_000), (OnlineOrders.Water, 2_000));

        var answers = await Task.WhenAll(
            Enumerable.Range(0, 6).Select(_ => orders.Holds.HoldAsync(orders.Context, order, default))
        );

        Assert.Single(answers.Distinct());
        Assert.Equal(["VOLTIC-500|3000"], await orders.HeldAsync(order));
        Assert.Equal("1", await orders.AuditsAsync("order.hold"));
        Assert.Single(orders.Shop.Outbox.Jobs.OfType<OrderMoved>());

        await orders.AddLineAsync(order, 3, OnlineOrders.Coke, 1_000);
        await RefusedAsync("CONFLICT", () => orders.Holds.HoldAsync(orders.Context, order, default));
        Assert.Equal(["VOLTIC-500|3000"], await orders.HeldAsync(order));
    }

    [Fact]
    public async Task Cancelling_gives_the_stock_back_at_once_and_the_order_cannot_hold_again()
    {
        await using var database = await Database.EmptyAsync();
        var orders = await OnlineOrders.OpenAsync(database);
        await orders.StockAsync(OnlineOrders.Water, 1_000);
        var first = await orders.PlaceAsync(HalfHour, (OnlineOrders.Water, 1_000));
        var second = await orders.PlaceAsync(HalfHour, (OnlineOrders.Water, 1_000));
        await orders.Holds.HoldAsync(orders.Context, first, default);
        await RefusedAsync("STOCK_SHORT", () => orders.Holds.HoldAsync(orders.Context, second, default));

        await orders.Holds.CancelAsync(orders.Context, first, default);
        await orders.Holds.CancelAsync(orders.Context, first, default);

        Assert.Equal("cancelled", await orders.StatusAsync(first));
        Assert.Equal(["VOLTIC-500|1000|cancelled"], await orders.HeldAsync(first));
        Assert.Equal("1", await orders.AuditsAsync("order.cancelled"));
        await orders.Holds.HoldAsync(orders.Context, second, default);
        await RefusedAsync("HOLD_ENDED", () => orders.Holds.HoldAsync(orders.Context, first, default));

        await database.RunAsync($"UPDATE online_order SET status = 'paid' WHERE id = '{second}'");
        await RefusedAsync("CONFLICT", () => orders.Holds.CancelAsync(orders.Context, second, default));
        Assert.Equal(["VOLTIC-500|1000"], await orders.HeldAsync(second));
    }

    [Fact]
    public async Task A_hold_past_its_time_frees_the_unit_even_before_anyone_releases_it()
    {
        await using var database = await Database.EmptyAsync();
        var orders = await OnlineOrders.OpenAsync(database);
        await orders.StockAsync(OnlineOrders.Water, 1_000);
        var late = await orders.PlaceAsync(HalfHour, (OnlineOrders.Water, 1_000));
        await orders.Holds.HoldAsync(orders.Context, late, default);
        await database.RunAsync("UPDATE online_order SET hold_expires_at = now(); UPDATE stock_hold SET expires_at = now()");

        var next = await orders.PlaceAsync(HalfHour, (OnlineOrders.Water, 1_000));
        await orders.Holds.HoldAsync(orders.Context, next, default);
        await RefusedAsync("HOLD_ENDED", () => orders.Holds.HoldAsync(orders.Context, late, default));
    }

    [Fact]
    public async Task Another_shop_or_branch_cannot_reach_the_order_and_its_stock_does_not_count()
    {
        await using var database = await Database.EmptyAsync();
        var orders = await OnlineOrders.OpenAsync(database);
        await database.RunAsync(
            "INSERT INTO branch (org_id, store_id, name, code) SELECT org_id, store_id, 'Kaneshie', 'BR02' FROM branch"
        );
        var kaneshie = Guid.Parse(await database.OneAsync("SELECT id FROM branch WHERE code = 'BR02'"));
        await orders.StockAsync(OnlineOrders.Water, 5_000, "Kaneshie");
        var order = await orders.PlaceAsync(HalfHour, (OnlineOrders.Water, 1_000));
        await RefusedAsync("STOCK_SHORT", () => orders.Holds.HoldAsync(orders.Context, order, default));
        await orders.StockAsync(OnlineOrders.Water, 1_000);

        CommandContext[] strangers =
        [
            orders.Context with
            {
                BranchId = kaneshie,
            },
            new CommandContext(Guid.CreateVersion7(), "test"),
        ];
        foreach (var stranger in strangers)
        {
            await RefusedAsync("NOT_FOUND", () => orders.Holds.HoldAsync(stranger, order, default));
            await RefusedAsync("NOT_FOUND", () => orders.Holds.CancelAsync(stranger, order, default));
        }
        Assert.Empty(await orders.HeldAsync(order));
        await orders.Holds.HoldAsync(orders.Context, order, default);
    }

    [Fact]
    public async Task A_command_that_fails_after_reserving_leaves_no_hold_audit_or_job()
    {
        await using var database = await Database.EmptyAsync();
        var orders = await OnlineOrders.OpenAsync(database);
        await orders.StockAsync(OnlineOrders.Water, 1_000);
        var order = await orders.PlaceAsync(HalfHour, (OnlineOrders.Water, 1_000));

        await RefusedAsync("LATER", () =>
            orders.Shop.Commands.RunAsync<bool>("order.place", orders.Context, async scope =>
            {
                await StockHolds.ReserveAsync(scope, order, default);
                throw new RuleException("LATER", "Something after the hold refused.");
            })
        );

        Assert.Empty(await orders.HeldAsync(order));
        Assert.Empty(orders.Shop.Outbox.Jobs.OfType<OrderMoved>());
        await orders.Holds.HoldAsync(orders.Context, order, default);
    }

    private static async Task RefusedAsync(string code, Func<Task> act) =>
        Assert.Equal(code, (await Assert.ThrowsAsync<RuleException>(act)).Code);
}
