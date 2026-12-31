using System.Diagnostics;
using NSec.Cryptography;
using Shopper.Application.Checkout;
using Shopper.Application.Setup;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

/// <summary>Chromium drives the public pages against a real service. Only the two external providers are local fakes.</summary>
public sealed class HostedBrowserTests
{
    [Fact]
    public async Task Owner_and_operator_on_separate_sessions()
    {
        var playwright = Environment.GetEnvironmentVariable("SHOPPER_PLAYWRIGHT");
        Assert.SkipUnless(playwright is not null, "Set SHOPPER_PLAYWRIGHT to the repository Playwright executable.");
        await using var db = await Database.EmptyAsync();
        var web = await WebCounter.OpenAsync(db);
        await PackLabels.SeedAsync(db);
        await new DemoStorefront(new Shop(db).Commands).OpenAsync(new(web.Cashier.OrgId, "test"), default);
        await db.RunAsync("UPDATE branch_fulfilment SET opens='00:00',closes='23:59',lead_minutes=0");
        await web.CustomerAsync(points: 200);
        await web.ScanAsync(WebCounter.Milo);
        await web.PayAsync(new Payment("cash", 700000));
        using var provider = new FakePaystack();
        using var sdc = new FakeSdc();
        using var issuer = new Key(
            SignatureAlgorithm.Ed25519,
            new KeyCreationParameters { ExportPolicy = KeyExportPolicies.AllowPlaintextExport }
        );
        await using var box = Box.CreateHost(db, "rose", provider.Address);
        await using var iris = Box.CreateHost(db, "iris", provider.Address);
        await using var aster = Box.CreateHost(db, "aster", provider.Address);
        await using var dahlia = Box.CreateHost(db, "dahlia", provider.Address);
        box.Settings["SHOPPER_PLATFORM_ORG"] = await db.OneAsync("SELECT id FROM org");
        await OperatorTests.SeedAsync(db);
        await OperatorTests.SeedBoxAsync(db);
        await OperatorHistoryTests.SeedAsync(db);
        await PaymentExceptionTests.SeedAsync(db, web.Cashier.OrgId);
        LicenceTests.SetKey(box, issuer);
        ShopAccountTests.Texts(box, provider);
        ShopChallengeTests.Configure(box, provider);
        provider.Say("/charge", "send_otp");
        provider.Say("/charge/submit_otp", "success");
        provider.Answers["/texts"] = () =>
            (
                200,
                (string?)
                    provider
                        .Asked.LastOrDefault(a =>
                            a.Path == ShopAccountTests.Send && (string?)a.Body?["recipients"]?[0] == "233241234567"
                        )
                        .Body?["message"]
                    ?? ""
            );
        box.Sdc = sdc.Address;
        box.Settings["SHOPPER_PUBLIC_ORIGIN"] = iris.Address.ToString();
        box.Settings["SHOPPER_STOREFRONT_ORIGIN"] = aster.Address.ToString();
        SignupTests.Configure(box, provider);
        await box.StartAsync();
        foreach (var host in new[] { iris, aster, dahlia })
        {
            host.CopySettingsFrom(box);
            await host.StartAsync();
        }
        provider.Answers["/inbox"] = () =>
            (200, (string?)provider.Asked.LastOrDefault(a => a.Path == "/emails").Body?["text"] ?? "");
        HostedCheckout.Initialize(provider);
        provider.Answers["/transaction/verify/"] = () =>
        {
            var id = provider.Asked.Last(a => a.Path.StartsWith("/transaction/verify/")).Path.Split('/')[3];
            var payment = provider
                .Asked.Single(a => a.Path == "/transaction/initialize" && (string?)a.Body?["reference"] == id)
                .Body!;
            if (((string)payment["callback_url"]!).Contains("/shop/"))
                return (200, $$$"""{"status":true,"data":{"status":"failed","reference":"{{{id}}}"}}""");
            HostedCheckout.Verify(provider, id, (long)payment["amount"]!);
            return provider.Answers[$"/transaction/verify/{id}"]();
        };

        var directory = Path.Combine(CheckoutPaths.Root, "tests");
        var output = Directory.CreateTempSubdirectory("shopper-public-");
        var start = new ProcessStartInfo(
            playwright,
            ["test", "-c", directory, "hosted/", "--workers=1", "--reporter=list", $"--output={output.FullName}"]
        )
        {
            WorkingDirectory = directory,
            RedirectStandardOutput = true,
        };
        start.Environment["SHOPPER_HOSTED"] = iris.Address.ToString();
        start.Environment["SHOPPER_STOREFRONT"] = aster.Address.ToString();
        start.Environment["SHOPPER_ADMIN"] = dahlia.Address.ToString();
        start.Environment["SHOPPER_PROVIDER"] = provider.Address.ToString();
        start.Environment["SHOPPER_TEST_KEY"] = FakePaystack.Key;
        using var test = Process.Start(start)!;
        var log = test.StandardOutput.ReadToEndAsync();
        await test.WaitForExitAsync();
        Assert.True(test.ExitCode == 0, await log);
        output.Delete(true);
        Assert.Equal(
            "1",
            await db.OneAsync("SELECT count(*) FROM licence_purchase WHERE status='paid' AND reference<>'paid-box'")
        );
        Assert.Equal(
            "1",
            await db.OneAsync(
                "SELECT count(*) FROM online_order o JOIN shop_account a ON a.org_id=o.org_id AND a.id=o.shop_account_id"
            )
        );
        Assert.Equal("rejected", await db.OneAsync("SELECT status FROM kyb_case"));
    }
}
