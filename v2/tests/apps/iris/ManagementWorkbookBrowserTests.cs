using System.Diagnostics;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

public sealed class ManagementWorkbookBrowserTests
{
    [Fact]
    public async Task Owner_selects_an_excel_workbook_in_the_browser()
    {
        var playwright = Environment.GetEnvironmentVariable("SHOPPER_PLAYWRIGHT");
        Assert.SkipUnless(playwright is not null, "Set SHOPPER_PLAYWRIGHT to the repository Playwright executable.");
        await using var database = await Database.EmptyAsync();
        await DemoRegister.CreateAsync(database);
        await using var iris = await Box.StartHostAsync(database, "iris");
        var directory = CheckoutPaths.Browser;
        var start = new ProcessStartInfo(
            playwright,
            ["test", "-c", directory, "management/workbook.spec.ts", "--workers=1", "--reporter=list"]
        )
        {
            WorkingDirectory = directory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        start.Environment["SHOPPER_WEB_URL"] = iris.Address.ToString();
        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        Assert.True(process.ExitCode == 0, (await stdout) + (await stderr));
    }
}
