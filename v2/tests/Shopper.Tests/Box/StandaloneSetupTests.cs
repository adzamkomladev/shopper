using System.Diagnostics;
using System.Reflection;
using Shopper.Application.Registers;
using Shopper.Contracts;
using Shopper.Persistence.Commands;
using Shopper.Sync;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

public sealed class StandaloneSetupTests
{
    private const string Password = "setup-test-owner-password";
    private const string Pin = "6274";
    private const string Input = """
        {"shopName":"Ansa Foods","shopCode":"ansa","name":"Naa Ansa","email":"naa@example.test","password":"setup-test-owner-password","pin":"6274"}
        """;

    [Fact]
    public async Task Fresh_standalone_setup_creates_one_usable_owner_without_demo_data_or_disclosing_credentials()
    {
        await using var database = await Database.EmptyAsync();
        var result = await SetupAsync(database);
        Assert.True(result.Completed, "setup did not exit");
        Assert.True(result.ExitCode == 0, $"Setup did not complete successfully: {result.Output}");
        Assert.DoesNotContain(Password, result.Output);
        Assert.DoesNotContain(Pin, result.Output);
        Assert.Equal("Ansa Foods|ansa", await database.OneAsync("SELECT name || '|' || slug FROM org"));
        Assert.Equal("Ansa Foods", await database.OneAsync("SELECT name FROM store"));
        Assert.Equal("Ansa Foods", await database.OneAsync("SELECT name FROM branch"));
        Assert.Equal("0", await database.OneAsync("SELECT count(*) FROM product"));
        Assert.Equal("1", await database.OneAsync("SELECT count(*) FROM audit_log WHERE command = 'org.provision'"));

        await using var box = await Box.StartAsync(database);
        using var client = new ShopClient(box.Address, new ServerTrust(null));
        var owner = await client.ManageAsync("naa@example.test", Password, "ansa");
        Assert.NotEmpty(owner.Token);
        var shop = new Shop(database);
        var orgId = Guid.Parse(await database.OneAsync("SELECT id FROM org"));
        var branchId = Guid.Parse(await database.OneAsync("SELECT id FROM branch"));
        var enrollment = new Enrollment(shop.Commands);
        var code = await enrollment.IssueAsync(new CommandContext(orgId, "test"), branchId, default);
        var (made, _, _) = await enrollment.ConsumeAsync(new EnrollRequest(orgId, code.Code, "Till 1"), "test", false, default);
        var register = new DemoRegister(
            new RegisterScope(orgId, made!.DeviceId, made.BranchId, made.StoreId),
            made.DeviceToken,
            made.ReceiptCodes
        );
        Assert.NotNull(await register.SignInAsync(shop, database, "Naa Ansa", Pin));
        var repeated = await SetupAsync(database);
        Assert.True(repeated.Completed, "setup did not exit");
        Assert.NotEqual(0, repeated.ExitCode);
        Assert.DoesNotContain(Password, repeated.Output);
        Assert.DoesNotContain(Pin, repeated.Output);
        Assert.Equal("1", await database.OneAsync("SELECT count(*) FROM org"));
        Assert.Equal("1", await database.OneAsync("SELECT count(*) FROM \"user\""));
    }

    [Fact]
    public async Task Hosted_server_refuses_standalone_setup_without_creating_a_shop()
    {
        await using var database = await Database.EmptyAsync();
        var result = await SetupAsync(database, hosted: true);
        Assert.True(result.Completed, "setup did not exit");
        Assert.NotEqual(0, result.ExitCode);
        Assert.DoesNotContain(Password, result.Output);
        Assert.DoesNotContain(Pin, result.Output);
        await using var box = await Box.StartAsync(database);
        Assert.Equal("0", await database.OneAsync("SELECT count(*) FROM org"));
    }

    private static async Task<(bool Completed, int ExitCode, string Output)> SetupAsync(Database database, bool hosted = false)
    {
        var configuration = typeof(Box).Assembly.GetCustomAttribute<AssemblyConfigurationAttribute>()!.Configuration;
        var binary = Box.Published
            ?? Path.GetFullPath(
                Path.Combine(AppContext.BaseDirectory, $"../../../../../src/Shopper.Api/bin/{configuration}/net10.0/shopper")
            );
        using var process = new Process();
        process.StartInfo = new ProcessStartInfo(binary, "setup")
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        process.StartInfo.Environment["SHOPPER_DATABASE"] = database.ConnectionString;
        if (hosted)
            process.StartInfo.Environment["SHOPPER_PUBLIC_ORIGIN"] = "https://example.test";
        process.Start();
        await process.StandardInput.WriteAsync(Input);
        process.StandardInput.Close();
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill();
            await process.WaitForExitAsync();
            return (false, -1, "setup did not exit");
        }
        return (true, process.ExitCode, await stdout + await stderr);
    }
}
