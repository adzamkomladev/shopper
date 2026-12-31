using System.Diagnostics;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

public sealed class ManagementKybBrowserTests
{
    [Fact]
    public async Task Owner_uploads_evidence_in_the_browser()
    {
        var playwright = Environment.GetEnvironmentVariable("SHOPPER_PLAYWRIGHT");
        Assert.SkipUnless(playwright is not null, "Set SHOPPER_PLAYWRIGHT to the repository Playwright executable.");
        await using var database = await Database.EmptyAsync();
        await DemoRegister.CreateAsync(database);
        var office = await Office.CreateAsync(database);
        using var provider = new FakePaystack();
        provider.Answers["/bank"] = () =>
            (200, """{"status":true,"data":[{"code":"030100","name":"Example Bank","active":true}]}""");
        await using var box = await Box.StartAsync(database, provider.Address);
        box.Settings["SHOPPER_PLATFORM_ORG"] = office.ToString();
        using var bucket = new OfficeBucket(box);
        await box.KillAsync();
        await box.StartAsync();
        await using var iris = await box.StartSiblingAsync("iris");
        var directory = CheckoutPaths.Browser;
        var start = new ProcessStartInfo(
            playwright,
            ["test", "-c", directory, "management/kyb.spec.ts", "--workers=1", "--reporter=list"]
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
