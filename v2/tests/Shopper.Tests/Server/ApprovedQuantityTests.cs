using System.Text.Json.Nodes;
using Shopper.Desktop.Storage;
using Shopper.Domain;
using Shopper.Domain.Sales;
using Shopper.Tests.Support;
using static Shopper.Tests.Support.WebCounter;

namespace Shopper.Tests.Server;

/// <summary>A manager agrees to a price for the quantity in front of them, not for whatever the line becomes.</summary>
public sealed class ApprovedQuantityTests
{
    [Fact]
    public async Task Browser_keeps_an_approved_price_to_the_quantity_the_manager_saw()
    {
        await using var db = await Database.EmptyAsync();
        var counter = await OpenAsync(db);
        var manager = await YawAsync(db);
        await counter.ScanAsync(Milo, Milo, Milo);
        var line = (await counter.ReadAsync()).Basket.Lines.Single().Id;
        Task Quantity(long thousandths) => counter.Checkout.SetQuantityAsync(counter.Cashier, line, thousandths, default);
        await AdjustAsync(counter, line, 620_000, manager);
        Assert.Equal(
            "3000",
            await db.OneAsync("SELECT payload->>'quantityThousandths' FROM audit_log WHERE command='basket.price.approve'")
        );
        Assert.Equal(
            $"3000|{manager}",
            await db.OneAsync(
                "SELECT concat_ws('|',payload->>'quantityThousandths',approver_id) FROM audit_log WHERE command='basket.price'"
            )
        );

        var (before, _) = await counter.ReadAsync();
        var refused = await Assert.ThrowsAsync<RuleException>(() => Quantity(4_000));
        Assert.Equal("OVERRIDE_QUANTITY", refused.Code);
        Assert.Contains("list price", refused.Message, StringComparison.Ordinal);
        var (after, _) = await counter.ReadAsync();
        Assert.Equal((before.Revision, before.Lines.Single()), (after.Revision, after.Lines.Single()));

        // One more of the same goes in at the list price, on a line of its own.
        await counter.ScanAsync(Milo);
        Assert.Equal(3 * 620_000 + 689_000, (await counter.ReadAsync()).Quote.Totals.Gross);
        await Quantity(2_000);
        await RefusedAsync("OVERRIDE_QUANTITY", () => Quantity(3_000));
    }

    [Fact]
    public async Task Browser_can_put_a_mistaken_price_back_but_only_with_the_same_permission()
    {
        await using var db = await Database.EmptyAsync();
        var counter = await OpenAsync(db);
        var manager = await YawAsync(db);
        await counter.ScanAsync(Milo);
        var line = (await counter.ReadAsync()).Basket.Lines.Single().Id;
        await RefusedAsync("OVERRIDE_INVALID", () => AdjustAsync(counter, line, 689_000, manager));
        await AdjustAsync(counter, line, 62_000, manager);
        await RefusedAsync("FORBIDDEN", () => AdjustAsync(counter, line, 689_000, null));
        await AdjustAsync(counter, line, 689_000, manager);
        var (basket, quote) = await counter.ReadAsync();
        Assert.Null(basket.Lines.Single().Override);
        Assert.Equal(689_000, quote.Totals.Gross);
        Assert.Equal(
            $"62000|689000|true|Typed wrong|{manager}",
            await db.OneAsync(
                """
                SELECT concat_ws('|',payload->>'before',payload->>'unitPrice',payload->>'cleared',payload->>'reason',approver_id)
                FROM audit_log WHERE command='basket.price' ORDER BY chain_seq DESC LIMIT 1
                """
            )
        );
        await RefusedAsync("OVERRIDE_INVALID", () => AdjustAsync(counter, line, 689_000, manager));
        await counter.Checkout.SetQuantityAsync(counter.Cashier, line, 2_000, default);
    }

    [Fact]
    public async Task Someone_who_may_set_prices_can_still_change_the_quantity_of_their_own()
    {
        await using var db = await Database.EmptyAsync();
        var counter = await OpenAsync(db, who: "Yaw Boateng");
        await counter.ScanAsync(Milo);
        var line = (await counter.ReadAsync()).Basket.Lines.Single().Id;
        await AdjustAsync(counter, line, 620_000, null);
        await counter.Checkout.SetQuantityAsync(counter.Cashier, line, 5_000, default);
        Assert.Equal(5 * 620_000, (await counter.ReadAsync()).Quote.Totals.Gross);
    }

    [Fact]
    public async Task Offline_till_holds_the_quantity_after_a_restart_and_can_clear_the_price()
    {
        await using var db = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(db);
        var manager = await YawAsync(db);
        await using var box = await Box.StartAsync(db);
        await using var till = await TestTill.EnrolAsync(box, db, shop);
        var cashier = await till.ReadyAsync();
        await till.Counter.ScanAsync(cashier, Milo);
        var basket = await till.Counter.ScanAsync(cashier, Milo);
        var line = basket.Touched!.Value;
        await box.KillAsync();
        var change = new LineAdjustment(line, 62_000, "Damaged label");
        await till.Counter.AdjustAsync(cashier, basket, change, manager, "1357");
        await till.RestartAsync();
        var saved = await till.Counter.ReadAsync(cashier);
        var audit = await LastPriceAsync(till);
        Assert.Equal(
            (2_000, manager.ToString()),
            (audit["quantityThousandths"]!.GetValue<long>(), audit["approverId"]!.GetValue<string>())
        );

        await RefusedAsync("OVERRIDE_QUANTITY", () => till.Counter.SetQuantityAsync(cashier, line, 3_000));
        var same = await till.Counter.ReadAsync(cashier);
        Assert.Equal((saved.Revision, 124_000), (same.Revision, same.Quote.Totals.Gross));
        Assert.Equal(2, (await till.Counter.ScanAsync(cashier, Milo)).Quote.Lines.Count);

        saved = await till.Counter.ReadAsync(cashier);
        var list = change with { Amount = 689_000 };
        await RefusedAsync("FORBIDDEN", () => till.Counter.AdjustAsync(cashier, saved, list));
        await till.Counter.AdjustAsync(cashier, saved, list, manager, "1357");
        audit = await LastPriceAsync(till);
        Assert.Equal((62_000, true), (audit["before"]!.GetValue<long>(), audit["cleared"]!.GetValue<bool>()));
        saved = await till.Counter.SetQuantityAsync(cashier, line, 3_000);
        Assert.Equal(4 * 689_000, saved.Quote.Totals.Gross);
    }

    private static async Task AdjustAsync(WebCounter counter, Guid line, long amount, Guid? manager)
    {
        var (basket, _) = await counter.ReadAsync();
        var edit = new LineAdjustment(line, amount, "Typed wrong");
        var pin = manager is null ? null : "1357";
        await counter.Pricing.ApplyAsync(counter.Cashier, basket.Id, basket.Revision, edit, manager, pin, default);
    }

    private static async Task<JsonNode> LastPriceAsync(TestTill till) =>
        JsonNode.Parse(
            await till.Till.Store.ReadAsync(db =>
                db.First(
                    $"SELECT payload FROM till_audit WHERE command = 'till.draft.price' ORDER BY chain_seq DESC LIMIT 1",
                    r => r.GetString(0)
                )!
            )
        )!;

    private static async Task<Guid> YawAsync(Database db) =>
        Guid.Parse(await db.OneAsync("SELECT id FROM \"user\" WHERE name='Yaw Boateng'"));
}
