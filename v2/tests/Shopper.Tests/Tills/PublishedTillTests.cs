using System.Diagnostics;
using Shopper.Tests.Support;

namespace Shopper.Tests.Tills;

/// <summary>
/// T01 and T05 on the file a shop installs: SHOPPER_TILL names the published till. It gets an empty environment, so it
/// cannot lean on a .NET install or anything else this machine happens to have.
/// </summary>
public sealed class PublishedTillTests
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

    private const string SignIn = """
        wait "Efua Mensah Cashier" 15
        click "Efua Mensah Cashier"
        type 1234
        key enter
        """;

    private static async Task RunAsync(string folder, string script)
    {
        using var till = Start(folder, script);
        await till.WaitForExitAsync();
        Assert.True(till.ExitCode == 0, Said(till));
    }

    private static Process Start(string folder, string script)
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
        start.Environment["SHOPPER_TILL_HOME"] = Path.Combine(folder, "till");
        return Process.Start(start)!;
    }

    private static string Said(Process till)
    {
        if (!till.HasExited)
            till.Kill();
        return till.StandardOutput.ReadToEnd() + till.StandardError.ReadToEnd();
    }
}
