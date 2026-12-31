using System.Diagnostics;
using System.Text.Json.Nodes;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

public sealed class LicenceSetupTests
{
    [Theory]
    [InlineData("valid", true)]
    [InlineData("stale", false)]
    [InlineData("missing", false)]
    public async Task Pinned_setup_requires_active_licence_and_uses_its_organisation(string state, bool allowed)
    {
        var root = Environment.GetEnvironmentVariable("SHOPPER_LICENCE_FIXTURES");
        var binary = Environment.GetEnvironmentVariable("SHOPPER_BOX");
        Assert.SkipUnless(
            Environment.GetEnvironmentVariable("SHOPPER_LICENCE_TESTS") == "1" && root is not null && binary is not null,
            "Set the test issuer fixtures and pinned SHOPPER_BOX."
        );
        var dir = Path.Combine(root!, state == "missing" ? "base" : state);
        await using var database = await Database.EmptyAsync();
        using var process = new Process();
        process.StartInfo = new ProcessStartInfo(binary!, "setup")
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        process.StartInfo.Environment["SHOPPER_DATABASE"] = database.ConnectionString;
        process.StartInfo.Environment["SHOPPER_LICENCE_DIR"] = dir;
        process.StartInfo.Environment["SHOPPER_MACHINE_ID_FILE"] = Path.Combine(dir, "machine-id");
        process.Start();
        await process.StandardInput.WriteAsync(
            """{"shopName":"Ansa Foods","shopCode":"ansa","name":"Naa Ansa","email":"naa@example.test","password":"setup-test-owner-password","pin":"6274"}"""
        );
        process.StandardInput.Close();
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill(true);
            await process.WaitForExitAsync();
            Assert.Fail("Setup did not exit.");
        }
        var output = await stdout + await stderr;
        if (!allowed)
        {
            Assert.NotEqual(0, process.ExitCode);
            Assert.Equal("0", await database.OneAsync("SELECT count(*) FROM org"));
            return;
        }
        Assert.True(process.ExitCode == 0, output);
        var licence = JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(dir, "licence.json")))!;
        Assert.Equal((string?)licence["org"], await database.OneAsync("SELECT id FROM org"));
        Assert.Equal("1", await database.OneAsync("SELECT count(*) FROM audit_log WHERE command='org.provision'"));
    }

    [Fact]
    public async Task Pinned_box_refuses_online_demo_without_creating_a_shop()
    {
        var root = Environment.GetEnvironmentVariable("SHOPPER_LICENCE_FIXTURES");
        var binary = Environment.GetEnvironmentVariable("SHOPPER_BOX");
        Assert.SkipUnless(
            Environment.GetEnvironmentVariable("SHOPPER_LICENCE_TESTS") == "1" && root is not null && binary is not null,
            "Set the test issuer fixtures and pinned SHOPPER_BOX."
        );
        var dir = Path.Combine(root!, "valid");
        await using var database = await Database.EmptyAsync();
        using var process = new Process();
        process.StartInfo = new ProcessStartInfo(binary!) { RedirectStandardOutput = true, RedirectStandardError = true };
        process.StartInfo.ArgumentList.Add("demo");
        process.StartInfo.ArgumentList.Add("online");
        process.StartInfo.Environment["SHOPPER_DATABASE"] = database.ConnectionString;
        process.StartInfo.Environment["SHOPPER_LICENCE_DIR"] = dir;
        process.StartInfo.Environment["SHOPPER_MACHINE_ID_FILE"] = Path.Combine(dir, "machine-id");
        process.Start();
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill(true);
            await process.WaitForExitAsync();
            Assert.Fail("Demo did not exit.");
        }
        _ = await stdout + await stderr;
        Assert.NotEqual(0, process.ExitCode);
        Assert.Equal("0", await database.OneAsync("SELECT count(*) FROM org"));
    }
}
