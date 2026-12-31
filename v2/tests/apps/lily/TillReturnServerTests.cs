using Shopper.Desktop.Registers;
using Shopper.Desktop.Returns;
using Shopper.Domain;
using Shopper.Domain.Receipts;
using Shopper.Domain.Refunds;
using Shopper.Domain.Sales;
using Shopper.Tests.Support;

namespace Shopper.Tests.Tills;

/// <summary>A return pays out once: however many tills try, and whatever becomes of the server's answer.</summary>
public sealed class TillReturnServerTests
{
    private const string Milo = "6034000120024";

    [Fact]
    public async Task Competing_registers_can_return_the_last_unit_only_once_even_after_restart()
    {
        await using var database = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        await using var first = await TestTill.EnrolAsync(box, database, shop, "Till 2");
        await using var second = await TestTill.EnrolAsync(box, database, shop, "Till 3");
        var efua = await first.ReadyAsync();
        var yaw = await second.ReadyAsync("Yaw Boateng", "1357");
        var receipt = (await first.SellAsync(efua, Milo, 700_000)).Receipt!;
        await first.Till.SyncOnceAsync();
        var here = await first.Till.Returns.OpenAsync(receipt.SaleId);
        var there = await second.Till.Returns.FindAsync(receipt.Header.ReceiptNumber!);

        // Hold both HTTP requests at the shop lock until they really overlap.
        await using var gate = await database.Source.OpenConnectionAsync();
        await using var command = gate.CreateCommand();
        command.CommandText = "SELECT pg_advisory_lock(hashtextextended((SELECT id::text FROM org), 0))";
        await command.ExecuteNonQueryAsync();
        var firstAnswer = Record.ExceptionAsync(() => first.Till.Returns.RefundAsync(efua, here, Whole(here)));
        var secondAnswer = Record.ExceptionAsync(() => second.Till.Returns.RefundAsync(yaw, there, Whole(there)));
        await Until.TrueAsync(async () =>
            await database.OneAsync(
                "SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND wait_event = 'advisory'"
            ) == "2"
        );
        command.CommandText = "SELECT pg_advisory_unlock_all()";
        await command.ExecuteNonQueryAsync();
        var answers = await Task.WhenAll(firstAnswer.AsTask(), secondAnswer.AsTask());
        Assert.Single(answers, error => error is null);
        Assert.Equal("REFUND_EXCEEDS_SALE", Assert.Single(answers.OfType<RuleException>()).Code);
        await box.KillAsync();
        await box.StartAsync();
        await first.Till.SyncOnceAsync();
        await second.Till.SyncOnceAsync();
        Assert.Equal("1", await database.OneAsync("SELECT count(*) FROM refund"));
        Assert.Equal("1", await database.OneAsync("SELECT count(*) FROM stock_movement WHERE reason = 'return'"));
        Assert.Equal("1", await database.OneAsync("SELECT count(*) FROM journal_entry WHERE source = 'refund'"));
        Assert.Equal("0", await database.OneAsync("SELECT sum(amount) FROM journal_line"));
    }

    [Fact]
    public async Task Two_tills_that_both_show_the_sale_as_whole_pay_it_back_once()
    {
        await using var database = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        await using var first = await TestTill.EnrolAsync(box, database, shop, "Till 2");
        await using var second = await TestTill.EnrolAsync(box, database, shop, "Till 3");
        var efua = await first.ReadyAsync();
        var yaw = await second.ReadyAsync("Yaw Boateng", "1357");
        var receipt = (await first.SellAsync(efua, Milo, 700_000)).Receipt!;
        await first.Till.SyncOnceAsync();

        var here = await first.Till.Returns.OpenAsync(receipt.SaleId);
        var there = await second.Till.Returns.FindAsync(receipt.Header.ReceiptNumber!);
        // The paper a customer holds and the copy of it stay the same, though the server knows the sale too.
        Assert.Equal(receipt.Header, here.Sold.Receipt!.Header);
        await second.Till.Returns.RefundAsync(yaw, there, Whole(there));
        await RefusedAsync(() => first.Till.Returns.RefundAsync(efua, here, Whole(here)));
        Assert.Equal("0", await first.OneAsync("SELECT count(*) FROM refund"));
        Assert.Equal("1", await database.OneAsync("SELECT count(*) FROM refund"));
        Assert.Equal("0", await first.OneAsync("SELECT count(*) FROM refund_attempt"));
    }

    [Fact]
    public async Task A_return_whose_answer_was_lost_is_finished_after_a_restart_not_made_again()
    {
        await using var database = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        await using var first = await TestTill.EnrolAsync(box, database, shop, "Till 2");
        await using var second = await TestTill.EnrolAsync(box, database, shop, "Till 3");
        var efua = await first.ReadyAsync();
        var yaw = await second.ReadyAsync("Yaw Boateng", "1357");
        var basket = await first.Counter.ScanAsync(efua, Milo);
        basket = await first.Counter.SetQuantityAsync(efua, basket.Quote.Lines[0].Draft.Id, 2_000);
        var receipt = (await first.Counter.PayAsync(efua, basket, TestTill.Cash(1_400_000))).Receipt!;
        await first.Till.SyncOnceAsync();
        var number = receipt.Header.ReceiptNumber!;
        var found = await second.Till.Returns.FindAsync(number);
        await box.KillAsync();
        var one = Whole(found) with { Lines = [new(found.Sold.Sale.Lines.Single().Id, 1_000)] };
        Assert.Equal("REFUND_UNANSWERED", await RefusedAsync(() => second.Till.Returns.RefundAsync(yaw, found, one)));

        await second.RestartAsync();
        await box.StartAsync();
        found = await second.Till.Returns.FindAsync(number);
        Assert.Equal((one.Id, 689_000), (found.Unanswered!.Id, found.Unanswered.Total));
        // Another one is not made beside it, whatever the form says now.
        Assert.Equal("REFUND_UNANSWERED", await RefusedAsync(() => second.Till.Returns.RefundAsync(yaw, found, Whole(found))));
        Assert.Equal(689_000, (await second.Till.Returns.ResumeAsync(yaw, found)).Total);
        Assert.Equal(one.Id.ToString(), await database.OneAsync("SELECT string_agg(id::text, ', ') FROM refund"));
        found = await second.Till.Returns.FindAsync(number);
        Assert.Null(found.Unanswered);
        Assert.Equal(1_000, found.Sold.Left(found.Sold.Sale.Lines.Single()));
    }

    /// <summary>Another till may have taken it back. A server that is only slow still knows, so nothing is paid out yet.</summary>
    [Fact]
    public async Task A_till_does_not_pay_back_its_own_sale_while_the_server_is_still_thinking()
    {
        await using var database = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        await using var till = await TestTill.EnrolAsync(box, database, shop);
        var efua = await till.ReadyAsync();
        var receipt = (await till.SellAsync(efua, Milo, 700_000)).Receipt!;
        await till.Till.SyncOnceAsync();
        var found = await till.Till.Returns.OpenAsync(receipt.SaleId);
        // The whole shop's lock, held as long as a slow server would.
        await using (var slow = await database.Source.OpenConnectionAsync())
        {
            await using var command = slow.CreateCommand();
            command.CommandText = "SELECT pg_advisory_lock(hashtextextended((SELECT id::text FROM org), 0))";
            await command.ExecuteNonQueryAsync();
            Assert.Equal("REFUND_UNANSWERED", await RefusedAsync(() => till.Till.Returns.RefundAsync(efua, found, Whole(found))));
            Assert.Equal("0", await till.OneAsync("SELECT count(*) FROM refund"));
            command.CommandText = "SELECT pg_advisory_unlock_all()";
            await command.ExecuteNonQueryAsync();
        }
        found = await till.Till.Returns.OpenAsync(receipt.SaleId);
        // A failed reconnect says nothing about the previous attempt.
        await box.KillAsync();
        Assert.Equal("REFUND_UNANSWERED", await RefusedAsync(() => till.Till.Returns.ResumeAsync(efua, found)));
        Assert.Equal("0", await till.OneAsync("SELECT count(*) FROM refund"));
        await box.StartAsync();
        // Pressed twice, it is one return.
        await Task.WhenAll(till.Till.Returns.ResumeAsync(efua, found), till.Till.Returns.ResumeAsync(efua, found));
        Assert.Equal("1", await till.OneAsync("SELECT count(*) FROM refund"));
        Assert.Equal("1", await database.OneAsync("SELECT count(*) FROM refund"));
    }

    [Fact]
    public async Task A_sale_that_grew_too_old_on_the_screen_needs_a_manager_after_all()
    {
        await using var database = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        await using var till = await TestTill.EnrolAsync(box, database, shop);
        var efua = await till.ReadyAsync();
        var receipt = (await till.SellAsync(efua, Milo, 700_000)).Receipt!;
        var found = await till.Till.Returns.OpenAsync(receipt.SaleId);
        Assert.False(found.NeedsManager);
        await till.Till.Store.WriteAsync(db =>
            TestTill.Rows(
                db,
                """
                INSERT INTO till_setting (org_id, device_id, revision, payload, updated_at)
                SELECT org_id, device_id, 1, '{"returnWindowDays":0}', '2026-01-01T00:00:00.000Z' FROM till_state
                """
            )
        );
        Assert.Equal("APPROVAL_REQUIRED", await RefusedAsync(() => till.Till.Returns.RefundAsync(efua, found, Whole(found))));
        Assert.True((await till.Till.Returns.AgainAsync(found)).NeedsManager);
    }

    private static ReturnOrder Whole(FoundSale found) =>
        new(
            Guid.CreateVersion7(),
            [.. found.Sold.Sale.Lines.Select(l => new ReturnedLine(l.Id, l.Tax.QuantityThousandths))],
            TenderKinds.Cash,
            "Wrong size"
        );

    private static async Task<string> RefusedAsync(Func<Task> attempt) => (await Assert.ThrowsAsync<RuleException>(attempt)).Code;
}
