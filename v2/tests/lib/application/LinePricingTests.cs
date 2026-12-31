using Shopper.Application.Checkout;
using Shopper.Domain.Sales;
using Shopper.Tests.Support;
using static Shopper.Tests.Support.WebCounter;

namespace Shopper.Tests.Server;

public sealed class LinePricingTests
{
    [Fact]
    public async Task Browser_checks_the_approver_and_the_draft_then_charges_the_agreed_price()
    {
        await using var db = await Database.EmptyAsync();
        var counter = await OpenAsync(db);
        var manager = await YawAsync(db);
        await counter.ScanAsync(Milo);
        var (basket, _) = await counter.ReadAsync();
        var change = new LineAdjustment(basket.Lines.Single().Id, 620_000, "Damaged label");
        Task Adjust(LineAdjustment edit, Guid? by = null, string? pin = null) =>
            counter.Pricing.ApplyAsync(counter.Cashier, basket.Id, basket.Revision, edit, by, pin, default);
        await RefusedAsync("FORBIDDEN", () => Adjust(change));
        await RefusedAsync("FORBIDDEN", () => Adjust(new(change.LineId, 20_000)));
        await RefusedAsync("APPROVAL_REFUSED", () => Adjust(change, manager, "0000"));
        await RefusedAsync("OVERRIDE_INVALID", () => Adjust(change with { Amount = 689_000 }, manager, "1357"));
        await Adjust(change, manager, "1357");
        await RefusedAsync("BASKET_CHANGED", () => Adjust(change with { Amount = 540_000 }, manager, "1357"));
        Assert.NotNull(await counter.PayAsync(new Payment("cash", 620_000)));
        await AssertSaleAsync(db, manager);
    }

    [Fact]
    public async Task Offline_override_needs_a_cached_manager_and_survives_reopen_and_replay()
    {
        await using var db = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(db);
        var manager = await YawAsync(db);
        await using var box = await Box.StartAsync(db);
        await using var till = await TestTill.EnrolAsync(box, db, shop);
        var cashier = await till.ReadyAsync();
        var basket = await till.Counter.ScanAsync(cashier, Milo);
        var change = new LineAdjustment(basket.Touched!.Value, 620_000, "Damaged label");
        await box.KillAsync();
        await RefusedAsync("FORBIDDEN", () => till.Counter.AdjustAsync(cashier, basket, change));
        await RefusedAsync("APPROVAL_INVALID", () => till.Counter.AdjustAsync(cashier, basket, change, manager, "0000"));
        await till.Counter.AdjustAsync(cashier, basket, change, manager, "1357");
        await till.RestartAsync();
        var saved = await till.Counter.ReadAsync(cashier);
        Assert.Equal(620_000, saved.Quote.Totals.Gross);
        Assert.NotNull((await till.Counter.PayAsync(cashier, saved, TestTill.Cash(620_000))).Receipt);
        await box.StartAsync();
        await till.Till.SyncOnceAsync();
        await till.Till.SyncOnceAsync();
        await AssertSaleAsync(db, manager);
    }

    [Fact]
    public async Task The_discount_comes_off_the_line_once_and_cannot_consume_money_already_taken()
    {
        await using var db = await Database.EmptyAsync();
        var counter = await OpenAsync(db, who: "Yaw Boateng");
        await counter.ScanAsync(Milo);
        Assert.Null(await counter.PayAsync(new Payment("card", 500_000, "741052")));
        var (basket, _) = await counter.ReadAsync();
        Task Discount(long amount) =>
            counter.Pricing.ApplyAsync(
                counter.Cashier,
                basket.Id,
                basket.Revision,
                new(basket.Lines.Single().Id, amount),
                null,
                null,
                default
            );
        await RefusedAsync("DISCOUNT_INVALID", () => Discount(700_000));
        await RefusedAsync("TENDER_ACTIVE", () => Discount(200_000));
        await Discount(39_000);
        Assert.NotNull(await counter.PayAsync(new Payment("cash", 150_000)));
        Assert.Equal("650000", await db.OneAsync("SELECT total FROM sale"));
        Assert.Equal("39000", await db.OneAsync("SELECT payload->>'discount' FROM sale_line"));
    }

    private static async Task<Guid> YawAsync(Database db) =>
        Guid.Parse(await db.OneAsync("SELECT id FROM \"user\" WHERE name='Yaw Boateng'"));

    private static async Task AssertSaleAsync(Database db, Guid manager)
    {
        Assert.Equal("620000", await db.OneAsync("SELECT total FROM sale"));
        Assert.Equal(
            $"689000|Damaged label|{manager}",
            await db.OneAsync(
                """
                SELECT concat_ws('|',payload->'override'->>'listPrice',payload->'override'->>'reason',
                  payload->'override'->>'approverId') FROM sale_line
                """
            )
        );
        Assert.Equal("0", await db.OneAsync("SELECT sum(amount) FROM journal_line"));
        Assert.Equal("1", await db.OneAsync("SELECT count(*) FROM stock_movement WHERE reason='sale'"));
    }
}
