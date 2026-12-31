using System.Diagnostics;
using Shopper.Tests.Support;

namespace Shopper.Tests.Tills;

/// <summary>
/// T01 and T05 on the file a shop installs: SHOPPER_TILL names the published till. It gets an empty environment, so it
/// cannot lean on a .NET install or anything else this machine happens to have.
/// </summary>
public sealed partial class PublishedTillTests
{
    private static readonly string? Published = Environment.GetEnvironmentVariable("SHOPPER_TILL");

    [Fact]
    public async Task A_sale_made_with_the_server_gone_survives_a_forced_exit_and_is_recorded_once()
    {
        Assert.SkipWhen(Published is null, "Set SHOPPER_TILL to a published till.");
        await using var database = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        var folder = TestTill.NewFolder();

        await RunAsync(
            folder,
            $"""
            wait "Set up this till" button 10
            focus "Shop’s address"
            type {box.Address}
            focus "Code"
            type {await TestTill.CodeAsync(database, shop)}
            focus "Name of this till"
            type Front till
            key enter
            {SignIn}
            wait "Cash in the drawer, GH₵" 10
            type 200
            key enter
            wait "Ready for the next customer" 10
            """
        );

        await box.KillAsync();
        var saved = Path.Combine(folder, "saved.png");
        using (
            var till = Start(
                folder,
                $"""
                {SignIn}
                wait "Ready for the next customer" 10
                type 6034000120024
                key enter
                wait "Remove Milo tin 400 g" 10
                key f5
                type 70
                key f5
                wait "Next customer" 10
                shot {saved}
                wait "nothing by this name, the till is killed here" 60
                """
            )
        )
        {
            await Until.TrueAsync(() => Task.FromResult(File.Exists(saved)), () => Said(till), seconds: 40);
            Assert.Equal("", await File.ReadAllTextAsync($"/proc/{till.Id}/task/{till.Id}/children"));
            till.Kill();
            await till.WaitForExitAsync();
        }
        Assert.Equal("0", await database.OneAsync("SELECT count(*) FROM sale"));

        await box.StartAsync();
        using var again = Start(folder, "wait \"nothing by this name, the till is killed here\" 60");
        await Until.TrueAsync(async () => await database.OneAsync("SELECT count(*) FROM sale") == "1", seconds: 40);
        again.Kill();
        await again.WaitForExitAsync();
        // And once more, in case the forced exit left the till thinking it still had something to send.
        await RunAsync(folder, $"{SignIn}\nwait \"Ready for the next customer\" 10\nwait \"Online\" 20");

        Assert.Equal("689000|700000|11000", await database.OneAsync("SELECT concat_ws('|', total, paid, change) FROM sale"));
        Assert.Equal(
            "-1000",
            await database.OneAsync("SELECT sum(quantity_thousandths) FROM stock_movement WHERE sale_id IS NOT NULL")
        );
        Assert.Equal("1|0", await database.OneAsync("SELECT count(DISTINCT entry_id) || '|' || sum(amount) FROM journal_line"));
    }

    [Fact]
    public async Task A_printer_a_customer_a_held_sale_and_a_return_work_in_it_too()
    {
        Assert.SkipWhen(Published is null, "Set SHOPPER_TILL to a published till.");
        await using var database = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        await using var till = await TestTill.EnrolAsync(box, database, shop);
        await using var printer = new FakePrinter();
        await till.ReadyAsync("Yaw Boateng", "1357");
        var home = await till.LeaveAsync();

        await RunAsync(
            TestTill.NewFolder(),
            $"""
            wait "Yaw Boateng Admin" 15
            click "Yaw Boateng Admin"
            type 1357
            key enter
            wait "Ready for the next customer" 10
            key alt+t
            wait "Epson" 10
            click "Epson"
            type 127.0.0.1
            key tab
            key ctrl+a
            type {printer.Port}
            key f5
            wait "Settings saved" 10
            key ctrl+2
            wait "Ready for the next customer" 10
            type 6034000120024
            key enter
            wait "Remove Milo tin 400 g" 10
            key f6
            type Red cap
            key enter
            wait "Go on with Red cap" 10
            key f7
            key enter
            wait "Remove Milo tin 400 g" 10
            key alt+u
            type esi
            wait "Auntie Esi Chop Bar Esi Quaye 0244111222" option 10
            key enter
            wait "May spend 2,000.00 on account" 10
            key alt+5
            type 20
            key f5
            wait "Take off On account 20.00" 10
            key f5
            wait "Print another copy" 10
            key alt+p
            wait "Choose a sale" 10
            key enter
            wait "Return goods" button 10
            key alt+e
            wait "Refund 48.90" 10
            type Tin was dented
            key f5
            wait "Give back in cash" 10
            wait "Print another copy" 10
            wait "Online" 20
            """,
            home
        );

        await Until.TrueAsync(async () => await database.OneAsync("SELECT count(*) FROM refund") == "1", seconds: 20);
        Assert.Equal("0", await database.OneAsync("SELECT sum(amount) FROM journal_line"));
        Assert.Contains("BR01-", printer.Jobs[0].Text, StringComparison.Ordinal);
        Assert.Contains("CREDIT NOTE", printer.Jobs[1].Text, StringComparison.Ordinal);
    }

    private const string SignIn = """
        wait "Efua Mensah Cashier" 15
        click "Efua Mensah Cashier"
        type 1234
        key enter
        """;

    private static async Task RunAsync(string folder, string script, string? home = null)
    {
        using var till = Start(folder, script, home);
        await till.WaitForExitAsync();
        Assert.True(till.ExitCode == 0, Said(till));
    }

    private static Process Start(string folder, string script, string? home = null, string? older = null)
    {
        var file = Path.Combine(folder, "script.txt");
        File.WriteAllText(file, script);
        var start = new ProcessStartInfo(Published!, ["--headless", file])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        start.Environment.Clear();
        start.Environment["HOME"] = folder;
        if (older is not null)
            start.Environment["SHOPPER_V1_HOME"] = older;
        start.Environment["SHOPPER_TILL_HOME"] = home ?? Path.Combine(folder, "till");
        return Process.Start(start)!;
    }

    private static string Said(Process till)
    {
        if (!till.HasExited)
            till.Kill();
        return till.StandardOutput.ReadToEnd() + till.StandardError.ReadToEnd();
    }
}
