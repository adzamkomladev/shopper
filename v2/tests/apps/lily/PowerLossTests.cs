using Shopper.Domain.Sales;
using Shopper.Tests.Support;
using SQLitePCL;

namespace Shopper.Tests.Tills;

/// <summary>T05: a disconnected cash sale, cut off at each point where it could be lost or doubled.</summary>
public sealed class PowerLossTests
{
    private const string Milo = "6034000120024";
    private const string Sales = "SELECT count(*) FROM local_sale";

    [Fact]
    public async Task Power_lost_before_the_commit_keeps_the_basket_and_after_it_keeps_the_sale()
    {
        await using var database = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(database);
        var box = await Box.StartAsync(database);
        await using var till = await TestTill.EnrolAsync(box, database, shop);
        var cashier = await till.ReadyAsync();
        var used = await till.OneAsync("SELECT receipt_last_used FROM till_state");
        await box.DisposeAsync();

        // What the disk holds at the last moment before the sale commits.
        var before = TestTill.NewFolder();
        var basket = await till.Counter.ScanAsync(cashier, Milo);
        await till.Till.Store.ReadAsync(db =>
        {
            raw.sqlite3_commit_hook(
                db.Handle,
                _ =>
                {
                    CopyDisk(till.Folder, before);
                    return 0;
                },
                null
            );
            return 0;
        });
        var paid = await till.Counter.PayAsync(cashier, basket, TestTill.Cash(100 * 10_000));
        await till.Till.Store.ReadAsync(db =>
        {
            raw.sqlite3_commit_hook(db.Handle, null, null);
            return 0;
        });
        var after = TestTill.NewFolder();
        CopyDisk(till.Folder, after);
        Assert.NotNull(paid.Receipt);

        await using (var cut = await TestTill.OpenAsync(before))
        {
            Assert.Equal("0", await cut.OneAsync(Sales));
            Assert.Equal("0", await cut.OneAsync("SELECT count(*) FROM outbox"));
            Assert.Equal(used, await cut.OneAsync("SELECT receipt_last_used FROM till_state"));
            // The customer is still standing there: the same basket takes the same payment.
            var again = await cut.Counter.ReadAsync(cashier);
            Assert.Equal(basket.Quote.Totals, again.Quote.Totals);
            var receipt = (await cut.Counter.PayAsync(cashier, again, TestTill.Cash(100 * 10_000))).Receipt;
            Assert.Equal(paid.Receipt.Header.ReceiptNumber, receipt!.Header.ReceiptNumber);
        }
        await using var kept = await TestTill.OpenAsync(after);
        Assert.Equal("1", await kept.OneAsync(Sales));
        Assert.Equal("1", await kept.OneAsync("SELECT count(*) FROM outbox"));
        Assert.Empty((await kept.Counter.ReadAsync(cashier)).Quote.Lines);
    }

    [Fact]
    public async Task A_lost_answer_and_two_reconnections_still_make_one_sale()
    {
        await using var database = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        await using var till = await TestTill.EnrolAsync(box, database, shop);
        var cashier = await till.ReadyAsync();

        await box.KillAsync();
        var receipt = (await till.SellAsync(cashier, Milo, 100 * 10_000)).Receipt!;
        await till.RestartAsync();
        var unanswered = TestTill.NewFolder();
        CopyDisk(till.Folder, unanswered);
        await box.StartAsync();
        await till.Till.SyncOnceAsync();
        Assert.Equal("0", await till.OneAsync("SELECT count(*) FROM outbox"));

        // The server took it, but this till died before it read the answer. It asks again, then once more.
        await using var forgetful = await TestTill.OpenAsync(unanswered);
        Assert.Equal("1", await forgetful.OneAsync("SELECT count(*) FROM outbox"));
        await forgetful.Till.SyncOnceAsync();
        await forgetful.RestartAsync();
        await forgetful.Till.SyncOnceAsync();

        Assert.Equal("0", await forgetful.OneAsync("SELECT count(*) FROM outbox"));
        Assert.Equal([receipt.Header.ReceiptNumber!], await database.RowsAsync("SELECT receipt_number FROM sale"));
        Assert.Equal(
            ["-1000"],
            await database.RowsAsync("SELECT quantity_thousandths FROM stock_movement WHERE sale_id IS NOT NULL")
        );
        Assert.Equal("1", await database.OneAsync("SELECT count(*) FROM journal_entry"));
        Assert.Equal("0", await database.OneAsync("SELECT sum(amount) FROM journal_line"));
        // Same rules on both sides: the hash the till wrote is the hash the server worked out.
        Assert.Equal(
            await forgetful.OneAsync("SELECT content_hash FROM local_sale"),
            await database.OneAsync("SELECT content_hash FROM sale")
        );
    }

    [Fact]
    public async Task A_double_press_on_pay_takes_the_money_once()
    {
        await using var database = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        await using var till = await TestTill.EnrolAsync(box, database, shop);
        var cashier = await till.ReadyAsync();
        var basket = await till.Counter.ScanAsync(cashier, Milo);

        var presses = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => PressAsync(till, cashier, basket)));

        Assert.Equal(["", "BASKET_CHANGED"], presses.Order());
        Assert.Equal("1", await till.OneAsync(Sales));
    }

    private static async Task<string> PressAsync(
        TestTill till,
        Desktop.Selling.Cashier cashier,
        Desktop.Selling.BasketView basket
    )
    {
        try
        {
            await till.Counter.PayAsync(cashier, basket, TestTill.Cash(100 * 10_000));
            return "";
        }
        catch (Domain.RuleException refused)
        {
            return refused.Code;
        }
    }

    /// <summary>What a computer would find on its disk if it lost power now.</summary>
    private static void CopyDisk(string from, string to)
    {
        foreach (var name in (string[])["register.json", "register.sqlite", "register.sqlite-wal"])
            if (File.Exists(Path.Combine(from, name)))
                File.Copy(Path.Combine(from, name), Path.Combine(to, name), overwrite: true);
    }
}
