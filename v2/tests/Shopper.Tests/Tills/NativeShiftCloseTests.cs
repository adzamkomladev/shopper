using Shopper.Desktop.Selling;
using Shopper.Domain;
using Shopper.Domain.Access;
using Shopper.Domain.Shifts;
using Shopper.Tests.Support;

namespace Shopper.Tests.Tills;

/// <summary>A shift from its float to its Z on a real encrypted till, with the box away for most of it.</summary>
public sealed class NativeShiftCloseTests
{
    /// <summary>2,189,000: a float of 2,000,000 and a Milo at 689,000, less 500,000 put in the safe.</summary>
    internal static readonly DrawerCount Exact = Count(
        (2_000_000, 1),
        (100_000, 1),
        (50_000, 1),
        (20_000, 1),
        (10_000, 1),
        (5_000, 1),
        (2_000, 2)
    );

    [Fact]
    public async Task A_shift_counted_blind_and_offline_closes_after_a_restart_and_reaches_the_box_once()
    {
        await using var database = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        await using var till = await TestTill.EnrolAsync(box, database, shop);
        var cashier = await till.ReadyAsync();
        await box.KillAsync();
        await till.SellAsync(cashier, WebCounter.Milo, 700_000);
        await till.Till.Shifts.DropAsync(cashier, 500_000, " Safe ");
        Assert.Equal("AMOUNT_INVALID", await CodeAsync(() => till.Till.Shifts.DropAsync(cashier, 0, null)));
        Assert.Equal("SHIFT_OPEN", await CodeAsync(() => till.Till.Shifts.CloseAsync(cashier)));

        await till.Till.Shifts.CountAsync(cashier, Exact);
        // The count is final, says nothing of what was expected, and stops the money.
        var blind = await till.Till.Shifts.CountedAsync(cashier);
        Assert.False(blind.NeedsManager);
        Assert.Null(blind.Variances);
        Assert.Equal("SHIFT_COUNTED", await CodeAsync(() => till.Till.Shifts.CountAsync(cashier, Exact)));
        Assert.Equal("SHIFT_COUNTED", await CodeAsync(() => till.Till.Shifts.DropAsync(cashier, 10_000, null)));
        Assert.Equal("SHIFT_COUNTED", await CodeAsync(() => till.SellAsync(cashier, WebCounter.Milo, 700_000)));

        await till.RestartAsync();
        var shifts = till.Till.Shifts;
        Assert.Equal("declared", (await shifts.CurrentAsync())!.Status);
        Assert.Equal("SHIFT_OPEN", await CodeAsync(() => shifts.OpenAsync(cashier, 0)));
        var report = await shifts.CloseAsync(cashier);
        Assert.Equal((2_189_000, 500_000), (report.Cash.Expected, report.Cash.Drops));
        Assert.Equal("Safe", Assert.Single(report.Movements).Reason);
        Assert.Null(report.ApproverId);
        Assert.Equal("SHIFT_REQUIRED", await CodeAsync(() => shifts.CloseAsync(cashier)));
        var kept = await till.Counter.ReadAsync(cashier);
        Assert.Equal("SHIFT_REQUIRED", await CodeAsync(() => till.Counter.PayAsync(cashier, kept, TestTill.Cash(700_000))));
        Assert.Equal("queued", Assert.Single(await shifts.ClosedAsync(cashier)).Status);

        // The basket that was refused is still there for the next shift, and its money belongs to that one.
        await shifts.OpenAsync(cashier, 0);
        Assert.NotNull((await till.Counter.PayAsync(cashier, kept, TestTill.Cash(700_000))).Receipt);
        await box.StartAsync();
        await till.Till.SyncOnceAsync();
        Assert.Equal((0, 0), (till.Till.Status.Pending, till.Till.Status.Blocked));

        // The answer was lost: the same Z goes up again and is recognised.
        await till.Till.Store.WriteAsync(db =>
            TestTill.Rows(db, "UPDATE shift SET accepted_at = NULL, result = NULL WHERE status = 'closed'")
        );
        await till.Till.SyncOnceAsync();
        var sent = Assert.Single(await shifts.ClosedAsync(cashier));
        Assert.Equal(("sent", report.ShiftId, 689_000), (sent.Status, sent.Report.ShiftId, sent.Report.Sales.Gross));
        Assert.Equal(
            $"{report.ShiftId}|2189000|2189000|50000",
            await database.OneAsync("SELECT concat_ws('|', id, expected_cash, declared_cash, variance_threshold) FROM shift")
        );
        Assert.Equal("1", await database.OneAsync("SELECT count(*) FROM audit_log WHERE command = 'shift.accept'"));
        Assert.Equal(
            "drop|500000|Safe",
            await database.OneAsync("SELECT concat_ws('|', kind, amount, reason) FROM shift_movement")
        );
        Assert.Equal(
            ["card|0", "cash|0", "momo|0"],
            await database.RowsAsync("SELECT concat_ws('|', tender, variance) FROM shift_tender ORDER BY tender")
        );
        Assert.Equal(["cash_drawer|-500000", "cash_safe|500000"], await JournalAsync(database));
        // The link the Z names is the one just before the close itself.
        Assert.Equal(report.Anchor.Hash, await till.OneAsync("SELECT prev_hash FROM till_audit WHERE command = 'shift.close'"));
    }

    [Fact]
    public async Task A_variance_over_the_limit_waits_for_a_managers_own_pin()
    {
        await using var database = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        await using var till = await TestTill.EnrolAsync(box, database, shop);
        var cashier = await till.ReadyAsync();
        var shifts = till.Till.Shifts;
        // Five cedis is the limit, and the drawer is 5.01 short.
        var short501 = Count((1_000_000, 1), (500_000, 1), (200_000, 2), (20_000, 2), (5_000, 1), (2_000, 2), (500, 1), (100, 4));
        await shifts.CountAsync(cashier, short501);
        Assert.True((await shifts.CountedAsync(cashier)).NeedsManager);
        var managers = await till.Till.Approvals.ManagersAsync(Permissions.ApproveShift);
        var manager = managers.Single(m => m.Name == "Yaw Boateng");
        Assert.Equal("APPROVAL_REQUIRED", await CodeAsync(() => shifts.CloseAsync(cashier)));
        Assert.Equal("APPROVAL_FORBIDDEN", await CodeAsync(() => shifts.CloseAsync(cashier, cashier.UserId, "1234")));
        Assert.Equal("APPROVAL_INVALID", await CodeAsync(() => shifts.CloseAsync(cashier, manager.Id, "0000")));
        Assert.Equal("declared", (await shifts.CurrentAsync())!.Status);

        var report = await shifts.CloseAsync(cashier, manager.Id, "1357");
        Assert.Equal((manager.Id, -50_100), (report.ApproverId, report.Variances[0].Variance));
        await till.Till.SyncOnceAsync();
        Assert.Equal((0, 0), (till.Till.Status.Pending, till.Till.Status.Blocked));
        Assert.Equal(
            $"{cashier.UserId}|{manager.Id}",
            await database.OneAsync("SELECT concat_ws('|', actor_id, approver_id) FROM audit_log WHERE command = 'shift.accept'")
        );
        Assert.Equal(["cash_drawer|-50100", "over_short|50100"], await JournalAsync(database));
    }

    [Fact]
    public async Task A_payment_already_in_a_basket_has_to_be_finished_before_the_count()
    {
        await using var shop = await OfflineShop.OpenAsync();
        var till = shop.Till;
        var cashier = await till.SignInAsync("Yaw Boateng", "1357");
        var basket = await till.Counter.ScanAsync(cashier, WebCounter.Milo);
        var part = await till.Counter.PayAsync(cashier, basket, TestTill.Cash(100_000));
        await till.Counter.HoldAsync(cashier, "Blue shirt");
        Assert.Equal("SHIFT_BUSY", await CodeAsync(() => till.Till.Shifts.CountAsync(cashier, Exact)));
        Assert.Equal("open", (await till.Till.Shifts.CurrentAsync())!.Status);
        var held = Assert.Single(await till.Counter.HeldAsync(cashier));
        Assert.NotNull(part.Basket);
        var back = await till.Counter.RecallAsync(cashier, held.Id);
        Assert.NotNull((await till.Counter.PayAsync(cashier, back, TestTill.Cash(600_000))).Receipt);
        await till.Till.Shifts.CountAsync(cashier, Exact);
        // Whoever may read reports sees what a cashier is not told.
        Assert.Equal(-500_000, (await till.Till.Shifts.CountedAsync(cashier)).Variances![0].Variance);
    }

    internal static DrawerCount Count(params (int Face, int Pieces)[] cash) =>
        DrawerCount.Of(cash.ToDictionary(c => c.Face.ToString(), c => c.Pieces), 0, 0);

    internal static async Task<string> CodeAsync(Func<Task> work) => (await Assert.ThrowsAsync<RuleException>(work)).Code;

    private static Task<List<string>> JournalAsync(Database database) =>
        database.RowsAsync(
            """
            SELECT concat_ws('|', a.system_key, l.amount) FROM journal_line l
            JOIN ledger_account a ON a.id = l.account_id JOIN journal_entry e ON e.id = l.entry_id
            WHERE e.source = 'shift' ORDER BY 1
            """
        );
}
