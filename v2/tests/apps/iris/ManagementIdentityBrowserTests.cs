using System.Diagnostics;
using System.Text.Json;
using Shopper.Tests.BoxProcess;
using Shopper.Tests.Support;

namespace Shopper.Tests.Tills;

/// <summary>Runs the identity browser cases against a private shop and in-memory fake SMS provider.</summary>
public sealed class ManagementIdentityBrowserTests
{
    [Fact]
    public async Task Browser_credit_and_role_checks_use_only_the_local_sms_fixture()
    {
        var playwright = Environment.GetEnvironmentVariable("SHOPPER_PLAYWRIGHT");
        Assert.SkipUnless(playwright is not null, "Set SHOPPER_PLAYWRIGHT to the repository Playwright executable.");
        await using var database = await Database.EmptyAsync();
        await DemoRegister.CreateAsync(database);
        using var provider = new FakePaystack();
        await using var box = await Box.StartAsync(database);
        ShopAccountTests.Texts(box, provider);
        await SignupTests.EnableAsync(box, provider);
        provider.Answers["/texts"] = () =>
        {
            var texts = provider.Asked.Where(a => a.Path == ShopAccountTests.Send).ToArray();
            return (
                200,
                JsonSerializer.Serialize(
                    new { count = texts.Length, message = (string?)texts.LastOrDefault().Body?["message"] ?? "" }
                )
            );
        };
        await using var iris = await box.StartSiblingAsync("iris");
        var directory = CheckoutPaths.Browser;
        var start = new ProcessStartInfo(
            playwright,
            ["test", "-c", directory, "management/identity.spec.ts", "--workers=1", "--reporter=list"]
        )
        {
            WorkingDirectory = directory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        start.Environment["SHOPPER_WEB_URL"] = iris.Address.ToString();
        start.Environment["SHOPPER_PROVIDER"] = provider.Address.ToString().TrimEnd('/');
        start.Environment["SHOPPER_IDENTITY_UI"] = "1";
        start.Environment["SHOPPER_TEST_KEY"] = FakePaystack.Key;
        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        Assert.True(process.ExitCode == 0, (await stdout) + (await stderr));
        Assert.Equal("420000", await database.OneAsync("SELECT credit_limit FROM customer WHERE name='Kofi Asare'"));
        Assert.Equal(
            "admin",
            await database.OneAsync(
                "SELECT r.name FROM member m JOIN role r ON r.id=m.role_id JOIN \"user\" u ON u.id=m.user_id WHERE u.email='efua@makola.test'"
            )
        );
    }
}
