using CushtyUI;
using Shopper.Desktop.Features;
using Shopper.Tests.Support;
using static Shopper.Tests.Tills.WindowTests;

namespace Shopper.Tests.Tills;

public sealed class SalesWindowTests
{
    [Fact]
    public async Task Choosing_another_receipt_while_the_first_is_loading_opens_the_second()
    {
        await using var database = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        await using var till = await TestTill.EnrolAsync(box, database, shop);
        var efua = await till.ReadyAsync();
        var earlier = (await till.SellAsync(efua, "6034000120024", 700_000)).Receipt!.Header.ReceiptNumber!;
        await till.SellAsync(efua, "2000001012369", 400_000);
        await till.Till.SyncOnceAsync();
        var folder = await till.LeaveAsync();
        await Task.Factory.StartNew(() => Choose(folder, database, earlier), TaskCreationOptions.LongRunning);
    }

    private static void Choose(string folder, Database database, string earlier)
    {
        using var fonts = FontLibrary.CreateDefault();
        var app = new TillApp(folder, Path.Combine(folder, "no-older-till"));
        using var window = new HeadlessHost(
            app,
            new HeadlessOptions
            {
                Width = 1024,
                Height = 700,
                Fonts = fonts,
            }
        );
        See(window, "Efua Mensah Cashier");
        window.Click("Efua Mensah Cashier");
        window.Type("1234");
        window.Key(Keys.Enter);
        See(window, "Ready for the next customer");
        window.Key(Keys.P, KeyModifiers.Alt);
        See(window, "Choose a sale");
        window.Settle();

        // Hold both lookups in PostgreSQL until the second selection has reached the box.
        using var db = database.Source.OpenConnection();
        using var transaction = db.BeginTransaction();
        using var command = db.CreateCommand();
        command.CommandText = "LOCK TABLE sale IN ACCESS EXCLUSIVE MODE";
        command.ExecuteNonQuery();
        command.CommandText = """
            SELECT count(*)::int FROM pg_locks WHERE relation = 'sale'::regclass
              AND database = (SELECT oid FROM pg_database WHERE datname = current_database()) AND NOT granted
            """;
        window.Key(Keys.Enter);
        window.WaitFor(() => (int)command.ExecuteScalar()! >= 1, 2, "the latest sale to be loading");
        window.Type(earlier);
        window.Key(Keys.Enter);
        window.WaitFor(() => (int)command.ExecuteScalar()! >= 2, 2, "the selected sale to be loading too");
        transaction.Commit();
        See(window, $"Receipt {earlier}", Role.Article);
        window.Key(Keys.E, KeyModifiers.Alt);
        See(window, "Refund 68.90");
        NothingToTripOn(window);
    }
}
