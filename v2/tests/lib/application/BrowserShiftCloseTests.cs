using Npgsql;
using Shopper.Application.Checkout;
using Shopper.Domain.Access;
using Shopper.Domain.Shifts;
using Shopper.Tests.Support;

namespace Shopper.Tests.Server;

/// <summary>The drawer is counted blind and once. A large difference needs a manager, and the Z never changes.</summary>
public sealed class BrowserShiftCloseTests
{
    [Fact]
    public async Task A_count_that_agrees_closes_and_only_a_person_opens_the_next_shift()
    {
        await using var database = await Database.EmptyAsync();
        var counter = await WebCounter.OpenAsync(database);
        await SellAsync(counter);
        var shift = (await counter.ShiftAsync())!;
        // 68.90 taken and 69.00 counted: ten pesewas over is within the shop's limit.
        Task<Guid?> Count() => counter.Closing.CountAsync(counter.Cashier, shift.Id, WebCounter.Counted(690_000), default);

        var closed = await Task.WhenAll(Count(), Count());

        Assert.All(closed, id => Assert.Equal(shift.Id, id));
        Assert.Equal(
            "689000|690000||0",
            await database.OneAsync(
                "SELECT concat_ws('|', expected_cash, declared_cash, coalesce(approver_id::text, ''), float) FROM shift"
            )
        );
        Assert.Equal(
            "cash:1000,card:0,momo:0",
            await database.OneAsync(
                "SELECT string_agg(tender || ':' || variance, ',' ORDER BY expected DESC, tender) FROM shift_tender"
            )
        );
        Assert.Equal("0", await database.OneAsync("SELECT sum(amount) FROM journal_line"));
        Assert.Equal(
            "-1000",
            await database.OneAsync(
                "SELECT l.amount FROM journal_line l JOIN ledger_account a ON a.id = l.account_id WHERE a.system_key = 'over_short'"
            )
        );
        // The Z names the last link of the audit chain before its own.
        Assert.Equal(
            "true",
            await database.OneAsync(
                """
                SELECT bool_and(a.prev_hash = s.anchor_hash AND a.chain_seq = s.anchor_seq + 1)::text
                FROM shift s JOIN audit_log a ON a.org_id = s.org_id AND a.command = 'shift.close'
                """
            )
        );
        foreach (var change in (string[])["UPDATE shift SET declared_cash = 0", "DELETE FROM shift_tender"])
            await Assert.ThrowsAsync<PostgresException>(() => database.RunAsync(change));

        await counter.ScanAsync(WebCounter.Milo);
        await WebCounter.RefusedAsync("SHIFT_REQUIRED", () => counter.PayAsync(new Payment("cash", 700_000)));
        Assert.Null(await counter.ShiftAsync());
        await counter.Shifts.OpenAsync(counter.Cashier, 500_000, default);
        await counter.PayAsync(new Payment("cash", 700_000));
        Assert.Equal(1_189_000, (await counter.TotalsAsync()).Cash.Expected);
    }

    [Fact]
    public async Task A_large_difference_waits_for_a_manager_and_cannot_be_counted_again()
    {
        await using var database = await Database.EmptyAsync();
        var counter = await WebCounter.OpenAsync(database);
        await SellAsync(counter);
        var shift = (await counter.ShiftAsync())!;
        Task<Guid?> Count(long cash) => counter.Closing.CountAsync(counter.Cashier, shift.Id, WebCounter.Counted(cash), default);
        Task<Guid> Close(Guid? manager, string? pin) =>
            counter.Closing.CloseAsync(counter.Cashier, shift.Id, manager, pin, default);
        await WebCounter.RefusedAsync("SHIFT_OPEN", () => Close(null, null));

        Assert.Null(await Count(600_000));

        Assert.Null(await Count(600_000));
        await WebCounter.RefusedAsync("SHIFT_COUNTED", () => Count(689_000));
        await counter.ScanAsync(WebCounter.Milo);
        await WebCounter.RefusedAsync("SHIFT_COUNTED", () => counter.PayAsync(new Payment("cash", 700_000)));
        await WebCounter.RefusedAsync("APPROVAL_REQUIRED", () => Close(null, null));
        List<Manager> managers;
        await using (var db = await database.Source.OpenConnectionAsync())
            managers = await ManagerPins.ListAsync(db, counter.Cashier, Permissions.ApproveShift, default);
        var yaw = managers.Single(m => m.Name == "Yaw Boateng").Id;
        await WebCounter.RefusedAsync("APPROVAL_REFUSED", () => Close(yaw, "0000"));
        // A cashier's own PIN is right, but it approves nothing.
        await WebCounter.RefusedAsync("APPROVAL_REFUSED", () => Close(counter.Cashier.UserId, "1234"));
        Assert.Equal("1", await database.OneAsync($"SELECT attempts FROM cashier_pin WHERE user_id = '{yaw}'"));
        Assert.Equal("0", await database.OneAsync("SELECT count(*) FROM shift"));

        Assert.Equal(shift.Id, await Close(yaw, "1357"));
        Assert.Equal(shift.Id, await Close(yaw, "1357"));

        Assert.Equal(
            $"{yaw}|-89000|z|50000",
            await database.OneAsync(
                "SELECT concat_ws('|', approver_id, report->'variances'->0->>'variance', report->>'kind', variance_threshold) FROM shift"
            )
        );
        Assert.Equal(yaw.ToString(), await database.OneAsync("SELECT approver_id FROM audit_log WHERE command = 'shift.close'"));
    }

    [Fact]
    public async Task Money_on_an_unfinished_sale_keeps_the_shift_open()
    {
        await using var database = await Database.EmptyAsync();
        var counter = await WebCounter.OpenAsync(database);
        await counter.ScanAsync(WebCounter.Milo);
        Assert.Null(await counter.PayAsync(new Payment("cash", 100_000)));
        var shift = (await counter.ShiftAsync())!;
        Task<Guid?> Count() => counter.Closing.CountAsync(counter.Cashier, shift.Id, WebCounter.Counted(689_000), default);

        await WebCounter.RefusedAsync("SHIFT_BUSY", Count);
        await counter.PayAsync(new Payment("cash", 589_000));

        Assert.Equal(shift.Id, await Count());
    }

    [Fact]
    public async Task Counts_are_real_notes_and_coins()
    {
        await using var database = await Database.EmptyAsync();
        var counter = await WebCounter.OpenAsync(database);
        await counter.Shifts.OpenAsync(counter.Cashier, 0, default);
        var shift = (await counter.ShiftAsync())!;

        foreach (var counts in (Dictionary<string, int>[])[new() { ["30000"] = 1 }, new() { ["10000"] = -1 }])
            await WebCounter.RefusedAsync("AMOUNT_INVALID", () =>
                counter.Closing.CountAsync(counter.Cashier, shift.Id, new DrawerTally(counts, 0, 0), default)
            );
        Assert.Equal("open", (await counter.ShiftAsync())!.Status);
    }

    private static async Task SellAsync(WebCounter counter)
    {
        await counter.ScanAsync(WebCounter.Milo);
        Assert.NotNull(await counter.PayAsync(new Payment("cash", 700_000)));
    }
}
