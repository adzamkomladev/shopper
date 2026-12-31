using Shopper.Application.Checkout;
using Shopper.Domain.Refunds;
using Shopper.Tests.Support;

namespace Shopper.Tests.Server;

/// <summary>Every cedi a browser register takes belongs to one shift, and nothing opens the next one by itself.</summary>
public sealed class BrowserShiftTests
{
    private const string Links = "SELECT string_agg(kind, ',' ORDER BY kind) FROM browser_shift_event";

    [Fact]
    public async Task The_first_sale_opens_an_empty_drawer_and_everything_after_it_is_in_that_shift()
    {
        await using var database = await Database.EmptyAsync();
        var counter = await WebCounter.OpenAsync(database);
        var customer = await counter.CustomerAsync();
        await counter.People.AttachAsync(counter.Cashier, null, default);
        await counter.ScanAsync(WebCounter.Milo, WebCounter.Milo);
        var (basket, _) = await counter.ReadAsync();
        Task<Guid?> Charge() =>
            counter.Charges.ChargeAsync(counter.Cashier, basket.Id, basket.Revision, [new Payment("cash", 2_000_000)], default);
        await Task.WhenAll(Charge(), Charge(), Charge());

        var returned = new ReturnedLine(basket.Lines[0].Id, 1_000);
        var refund = new RefundOrder(Guid.CreateVersion7(), basket.Id, [returned], "cash", "Damaged");
        await counter.Refunds.RefundAsync(counter.Cashier, refund, default);
        await counter.Refunds.RefundAsync(counter.Cashier, refund, default);
        var payment = Guid.CreateVersion7();
        for (var press = 0; press < 2; press++)
            await counter.Accounts.RecordAsync(
                counter.Cashier.Context("test"),
                payment,
                customer,
                "cash",
                100_000,
                null,
                default,
                counter.Cashier
            );

        var shift = (await counter.ShiftAsync())!;
        Assert.Equal((0, "open"), (shift.Float, shift.Status));
        Assert.Equal("payment,refund,sale", await database.OneAsync(Links));
        Assert.Equal(shift.Id.ToString(), await database.OneAsync("SELECT shift_id FROM credit_entry"));
        var totals = await counter.TotalsAsync();
        Assert.Equal((1, 1, 100_000), (totals.Sales.Count, totals.Refunds.Count, totals.Account.Payments.Cash));
        Assert.Equal(1_378_000 - 689_000 + 100_000, totals.Cash.Expected);
        Assert.Equal("1", await database.OneAsync("SELECT count(*) FROM audit_log WHERE command = 'shift.open'"));
    }

    [Fact]
    public async Task A_refused_sale_leaves_no_shift_behind()
    {
        await using var database = await Database.EmptyAsync();
        var counter = await WebCounter.OpenAsync(database);
        await counter.ScanAsync(WebCounter.Milo);

        await WebCounter.RefusedAsync("TENDER_INVALID", () => counter.PayAsync(new Payment("card", 100_000, "")));

        Assert.Equal("0", await database.OneAsync("SELECT count(*) FROM browser_shift"));
    }

    [Fact]
    public async Task Two_tabs_open_one_shift_and_send_a_drop_once()
    {
        await using var database = await Database.EmptyAsync();
        var counter = await WebCounter.OpenAsync(database);
        var opened = await Task.WhenAll(
            Enumerable
                .Range(0, 4)
                .Select(async _ => await Record.ExceptionAsync(() => counter.Shifts.OpenAsync(counter.Cashier, 500_000, default)))
        );
        Assert.Single(opened, e => e is null);
        var shift = (await counter.ShiftAsync())!;
        var drop = new ShiftMove(Guid.CreateVersion7(), shift.Id, "drop", 200_000, "To the safe");
        Task Move(ShiftMove move) => counter.Shifts.MoveAsync(counter.Cashier, move, default);

        await Task.WhenAll(Move(drop), Move(drop));
        await Move(new ShiftMove(Guid.CreateVersion7(), shift.Id, "no_sale", 0, "Change for a customer"));

        Assert.Equal(300_000, (await counter.TotalsAsync()).Cash.Expected);
        Assert.Equal("2", await database.OneAsync("SELECT count(*) FROM browser_shift_movement"));
        await WebCounter.RefusedAsync("CONFLICT", () => Move(drop with { Amount = 100_000 }));
        await WebCounter.RefusedAsync("REASON_REQUIRED", () =>
            Move(new ShiftMove(Guid.CreateVersion7(), shift.Id, "no_sale", 0, " "))
        );
        await WebCounter.RefusedAsync("SHIFT_CHANGED", () =>
            Move(drop with { Id = Guid.CreateVersion7(), ShiftId = Guid.CreateVersion7() })
        );
    }

    [Fact]
    public async Task Whoever_may_no_longer_open_shifts_is_refused_at_once()
    {
        await using var database = await Database.EmptyAsync();
        var counter = await WebCounter.OpenAsync(database);
        await database.RunAsync(
            "DELETE FROM role_permission WHERE permission_id IN (SELECT id FROM permission WHERE code = 'shift.write')"
        );

        await WebCounter.RefusedAsync("PERMISSION_DENIED", () => counter.Shifts.OpenAsync(counter.Cashier, 0, default));
        await counter.ScanAsync(WebCounter.Milo);
        await WebCounter.RefusedAsync("SHIFT_REQUIRED", () => counter.PayAsync(new Payment("cash", 700_000)));
        Assert.Equal("0", await database.OneAsync("SELECT count(*) FROM browser_shift"));
    }

    [Fact]
    public async Task A_revoked_session_cannot_touch_the_drawer()
    {
        await using var database = await Database.EmptyAsync();
        var counter = await WebCounter.OpenAsync(database);
        await counter.Shifts.OpenAsync(counter.Cashier, 0, default);
        var shift = (await counter.ShiftAsync())!;
        await database.RunAsync("UPDATE cashier_session SET revoked_at = now()");

        await WebCounter.RefusedAsync("INVALID_SESSION", () =>
            counter.Closing.CountAsync(counter.Cashier, shift.Id, WebCounter.Counted(0), default)
        );
        Assert.Equal("open", (await counter.ShiftAsync())!.Status);
    }
}
