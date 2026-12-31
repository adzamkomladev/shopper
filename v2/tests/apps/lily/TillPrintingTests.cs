using Shopper.Desktop.Printing;
using Shopper.Desktop.Registers;
using Shopper.Desktop.Returns;
using Shopper.Desktop.Selling;
using Shopper.Domain;
using Shopper.Domain.Refunds;
using Shopper.Domain.Sales;
using Shopper.Tests.Support;

namespace Shopper.Tests.Tills;

/// <summary>Receipts on paper: printed once by themselves, never at the cost of a sale, and marked when printed again.</summary>
public sealed class TillPrintingTests
{
    private const string Milo = "6034000120024";

    [Fact]
    public async Task A_cash_sale_prints_and_opens_the_drawer_once_and_a_second_copy_says_so()
    {
        await using var database = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        await using var till = await TestTill.EnrolAsync(box, database, shop);
        await using var printer = new FakePrinter();
        var yaw = await till.ReadyAsync("Yaw Boateng", "1357");
        await SetUpAsync(till, yaw, printer.Port);
        var receipt = (await till.SellAsync(yaw, Milo, 1_000_000)).Receipt!;

        await till.Till.Printing.AfterAsync(yaw, receipt);
        var first = await printer.JobAsync(1);
        Assert.Contains(receipt.Header.ReceiptNumber!, first.Text, StringComparison.Ordinal);
        Assert.Equal((1, false), (first.Kicks, first.Text.Contains("REPRINT", StringComparison.Ordinal)));
        Assert.Equal(PrintOutcome.Printed, till.Till.Printing.Last!.Outcome);

        await till.Till.Printing.CopyAsync(yaw, receipt);
        var copy = await printer.JobAsync(2);
        Assert.Contains("*** REPRINT ***", copy.Text, StringComparison.Ordinal);
        Assert.Equal(0, copy.Kicks);
        Assert.Equal("1||1", await till.OneAsync("SELECT printed_at IS NOT NULL, print_error, reprints FROM receipt_output"));
        Assert.Equal(["receipt.print", "receipt.reprint"], await PrintsAsync(till));

        // Goods back in cash: the credit note prints, the drawer opens, and the sale's own record is left alone.
        var found = await till.Till.Returns.OpenAsync(receipt.SaleId);
        var lines = found.Sold.Sale.Lines.Select(l => new ReturnedLine(l.Id, 1_000)).ToList();
        var order = new ReturnOrder(Guid.CreateVersion7(), lines, TenderKinds.Cash, "Tin was dented");
        await till.Till.Printing.AfterAsync(yaw, await till.Till.Returns.RefundAsync(yaw, found, order));
        var note = await printer.JobAsync(3);
        Assert.Contains("CREDIT NOTE", note.Text, StringComparison.Ordinal);
        Assert.Equal((1, 2), (note.Kicks, (await PrintsAsync(till)).Count));
    }

    [Fact]
    public async Task A_printer_that_is_off_costs_nothing_but_the_paper()
    {
        await using var database = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        await using var till = await TestTill.EnrolAsync(box, database, shop);
        var yaw = await till.ReadyAsync("Yaw Boateng", "1357");
        var port = FakePrinter.DeadPort();
        await SetUpAsync(till, yaw, port);
        var receipt = (await till.SellAsync(yaw, Milo, 1_000_000)).Receipt!;

        await till.Till.Printing.AfterAsync(yaw, receipt);
        Assert.Equal(PrintOutcome.Failed, till.Till.Printing.Last!.Outcome);
        Assert.Contains($"127.0.0.1:{port}", till.Till.Printing.Last.Problem!, StringComparison.Ordinal);
        Assert.Equal("1", await till.OneAsync("SELECT count(*) FROM outbox"));
        Assert.Equal(
            "1|0",
            await till.OneAsync("SELECT print_error <> '', reprints FROM receipt_output WHERE printed_at IS NULL")
        );

        // Switched on again. No copy came out before, so this one is the original.
        await using var printer = new FakePrinter(port, keepsLineOpen: true);
        await till.Till.Printing.CopyAsync(yaw, receipt);
        var job = await printer.JobAsync(1);
        Assert.Equal((0, false), (job.Kicks, job.Text.Contains("REPRINT", StringComparison.Ordinal)));
        Assert.Equal(["receipt.print.failed", "receipt.print"], await PrintsAsync(till));
        Assert.Equal("1||0", await till.OneAsync("SELECT printed_at IS NOT NULL, print_error, reprints FROM receipt_output"));
    }

    [Fact]
    public async Task With_printing_off_only_the_drawer_opens_and_only_for_cash()
    {
        await using var database = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        await using var till = await TestTill.EnrolAsync(box, database, shop);
        await using var printer = new FakePrinter();
        var yaw = await till.ReadyAsync("Yaw Boateng", "1357");
        // Nothing is set up yet: a sale says nothing about printing, and asking for paper says why there is none.
        var unprinted = (await till.SellAsync(yaw, Milo, 1_000_000)).Receipt!;
        await till.Till.Printing.AfterAsync(yaw, unprinted);
        Assert.Null(till.Till.Printing.Last);
        var refused = await Assert.ThrowsAsync<RuleException>(() => till.Till.Printing.CopyAsync(yaw, unprinted));
        Assert.Equal("PRINTER_UNCONFIGURED", refused.Code);

        await SetUpAsync(till, yaw, printer.Port, automatic: false);
        await till.Till.Printing.AfterAsync(yaw, (await till.SellAsync(yaw, Milo, 1_000_000)).Receipt!);
        Assert.Equal([0x1B, 0x40, 0x1B, 0x70, 0, 25, 250], (await printer.JobAsync(1)).Bytes);
        var basket = await till.Counter.ScanAsync(yaw, Milo);
        var card = new SaleTender(Guid.CreateVersion7(), TenderKinds.Card, 689_000, ApprovalCode: "A123", Last4: "1234");
        await till.Till.Printing.AfterAsync(yaw, (await till.Counter.PayAsync(yaw, basket, card)).Receipt!);
        Assert.Single(printer.Jobs);
        Assert.Empty(await PrintsAsync(till));
    }

    [Fact]
    public async Task Trying_the_drawer_is_on_record_and_a_file_is_not_a_printer()
    {
        await using var database = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        await using var till = await TestTill.EnrolAsync(box, database, shop);
        await using var printer = new FakePrinter();
        await till.Till.SyncOnceAsync();
        var yaw = await till.SignInAsync("Yaw Boateng", "1357");
        Task OpenAsync() => till.Till.Printing.OpenDrawerAsync(yaw, Network(printer.Port));
        Assert.Equal("SHIFT_REQUIRED", await RefusedAsync(OpenAsync));
        await till.Till.Shifts.OpenAsync(yaw, 0);
        await OpenAsync();
        await printer.JobAsync(1);
        Assert.Equal("no_sale|0|Drawer test", await till.OneAsync("SELECT kind, amount, reason FROM shift_movement"));
        if (OperatingSystem.IsWindows())
            return;
        var letter = Path.Combine(till.Folder, "letter.txt");
        await File.WriteAllTextAsync(letter, "Dear Ama");
        var file = new Printer("epson", new("serial", Path: letter, BaudRate: 9600));
        await RefusedAsync(() => till.Till.Printing.TestAsync(yaw, file, 80));
        Assert.Equal("Dear Ama", await File.ReadAllTextAsync(letter));
    }

    [Fact]
    public async Task Settings_are_a_managers_and_keep_what_this_version_does_not_show()
    {
        await using var database = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        await using var till = await TestTill.EnrolAsync(box, database, shop);
        var efua = await till.ReadyAsync();
        var desk = till.Till.Settings;
        var fresh = await desk.ReadAsync();
        Assert.Equal(
            (0, true, 80, 30),
            (fresh.Revision, fresh.Value.PrintAutomatically, fresh.Value.PaperMm, fresh.Value.ReturnWindowDays)
        );
        Assert.Equal("FORBIDDEN", await RefusedAsync(() => desk.SaveAsync(efua, fresh.Value, 0)));

        // As v1 left it, with a scanner and a drawer limit v2 has no screen for.
        const string scanner = """{"kind":"serial","path":"COM3","baudRate":9600}""";
        const string v1 =
            $$"""{"storeName":"Makola","registerName":"Front","printAutomatically":true,"paperMm":80,"clearCartAfterSale":false,"requirePinForReturns":false,"returnWindowDays":30,"varianceThreshold":70000,"printer":null,"scanner":{{scanner}},"display":null}""";
        var ids = (till.Till.Register.OrgId, till.Till.Register.DeviceId);
        await till.Till.Store.WriteAsync(db =>
        {
            using var insert = db.CreateCommand();
            insert.CommandText =
                $"INSERT INTO till_setting VALUES ('{ids.OrgId}', '{ids.DeviceId}', 4, '{v1}', '2026-10-01T00:00:00.000Z')";
            return insert.ExecuteNonQuery();
        });
        var yaw = await till.SignInAsync("Yaw Boateng", "1357");
        var saved = await desk.ReadAsync();
        var next = saved.Value with { Printer = Network(9100), RequirePinForReturns = true };
        Assert.Equal("REVISION_STALE", await RefusedAsync(() => desk.SaveAsync(yaw, next, 3)));
        var clash = next with { Printer = new("epson", new("serial", Path: "COM3", BaudRate: 9600)) };
        Assert.Equal("SETTINGS_PATH", await RefusedAsync(() => desk.SaveAsync(yaw, clash, 4)));
        Assert.Equal(
            "SETTINGS_HOST",
            await RefusedAsync(() => desk.SaveAsync(yaw, next with { Printer = Network(9100, "999.1.1.1") }, 4))
        );
        await desk.SaveAsync(yaw, next, 4);

        const string printer = """{"model":"epson","connection":{"kind":"network","host":"127.0.0.1","port":9100}}""";
        var expected = v1.Replace("\"requirePinForReturns\":false", "\"requirePinForReturns\":true", StringComparison.Ordinal)
            .Replace("\"printer\":null", $"\"printer\":{printer}", StringComparison.Ordinal);
        Assert.Equal($"5|{expected}", await till.OneAsync("SELECT revision, payload FROM till_setting"));
        Assert.Equal(
            """{"revision":5,"returnsNeedManagerApproval":{"before":false,"after":true},"returnWindowDays":{"before":30,"after":30}}|1|1""",
            await till.OneAsync(
                "SELECT payload, before LIKE '%\"printer\":null%', after LIKE '%127.0.0.1%' FROM till_audit WHERE command = 'till.settings.save'"
            )
        );
        Assert.NotEqual(0, (await till.Till.Store.ReadAsync(OlderTillTests.Verify)).Count);
    }

    private static Printer Network(int port, string host = "127.0.0.1") => new("epson", new("network", host, port));

    private static async Task SetUpAsync(TestTill till, Cashier manager, int port, bool automatic = true)
    {
        var now = await till.Till.Settings.ReadAsync();
        var next = now.Value with { Printer = Network(port), PrintAutomatically = automatic };
        await till.Till.Settings.SaveAsync(manager, next, now.Revision);
    }

    private static Task<List<string>> PrintsAsync(TestTill till) =>
        till.RowsAsync("SELECT command FROM till_audit WHERE command LIKE 'receipt.%' ORDER BY chain_seq");

    private static async Task<string> RefusedAsync(Func<Task> act) => (await Assert.ThrowsAsync<RuleException>(act)).Code;
}
