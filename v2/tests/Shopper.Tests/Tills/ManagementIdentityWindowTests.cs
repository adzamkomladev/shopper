using System.Text.RegularExpressions;
using CushtyUI;
using Shopper.Desktop.Features;
using Shopper.Tests.BoxProcess;
using Shopper.Tests.Support;
using static Shopper.Tests.Tills.WindowTests;

namespace Shopper.Tests.Tills;

public sealed class ManagementIdentityWindowTests
{
    [Fact]
    public async Task Cashier_corrects_a_wrong_code_with_a_new_request_in_the_native_office()
    {
        await using var db = await Database.EmptyAsync();
        await DemoRegister.CreateAsync(db);
        using var sms = new FakePaystack();
        await using var box = await Box.StartAsync(db);
        ShopAccountTests.Texts(box, sms);
        await SignupTests.EnableAsync(box, sms);
        var folder = TestTill.NewFolder();
        await Task.Factory.StartNew(
            () =>
            {
                using var fonts = FontLibrary.CreateDefault();
                var app = new TillApp(folder, Path.Combine(folder, "no-older-till"));
                using var window = new HeadlessHost(
                    app,
                    new HeadlessOptions
                    {
                        Width = 1366,
                        Height = 768,
                        Fonts = fonts,
                    }
                );
                See(window, "Manage the shop instead");
                window.Key(Keys.D1, KeyModifiers.Ctrl);
                window.TypeInto("Shop’s address", box.Address.ToString());
                window.TypeInto("Shop code", "makola");
                window.TypeInto("Email", "ama@makola.test");
                window.TypeInto("Password", "makola-owner");
                window.Key(Keys.Enter);
                See(window, "Customers");
                window.Click("Customers");
                See(window, "Start credit check Kofi Asare");
                window.Click("Start credit check Kofi Asare");
                window.TypeInto("Requested credit limit", "42.00");
                window.Key(Keys.Enter);
                See(window, "Start credit check?", Role.Dialog);
                window.Key(Keys.Tab);
                window.Key(Keys.Enter);
                window.WaitFor(() => sms.Asked.Any(a => a.Path == ShopAccountTests.Send), 30, "fake text delivered");
                var text = (string?)sms.Asked.Last(a => a.Path == ShopAccountTests.Send).Body?["message"] ?? "";
                var code = Regex.Match(text, @"\b\d{6}\b").Value;
                Assert.Equal(6, code.Length);
                See(window, "Identity checks");
                window.Click("Identity checks");
                See(window, "Check code Kofi Asare");
                window.Click("Check code Kofi Asare");
                window.TypeInto("Six-digit code", code == "000000" ? "000001" : "000000");
                window.Key(Keys.Enter);
                window.WaitFor(
                    () => db.OneAsync("SELECT coalesce(sum(otp_attempts),0) FROM kyc_case").GetAwaiter().GetResult() == "1",
                    20,
                    "wrong code recorded"
                );
                window.Settle();
                window.Focus("Six-digit code");
                window.Key(Keys.A, KeyModifiers.Ctrl);
                window.Type(code);
                window.Key(Keys.Enter);
                window.WaitFor(
                    () => db.OneAsync("SELECT count(*) FROM kyc_case WHERE status='id_needed'").GetAwaiter().GetResult() == "1",
                    20,
                    "correct code accepted"
                );
                window.Settle();
                window.Close();
                app.Closing.GetAwaiter().GetResult();
            },
            TaskCreationOptions.LongRunning
        );
        Assert.Equal("1", await db.OneAsync("SELECT count(*) FROM management_request WHERE code_rejected"));
        Assert.Equal(
            "1",
            await db.OneAsync(
                "SELECT count(*) FROM audit_log WHERE command='management.change' AND payload->>'section'='kyc' AND payload->>'action'='verify'"
            )
        );
        Assert.Equal(
            "1",
            await db.OneAsync(
                "SELECT count(*) FROM management_request r JOIN audit_log a ON r.id::text=a.payload->>'requestId' WHERE a.command='management.change' AND a.payload->>'section'='kyc' AND a.payload->>'action'='verify' AND NOT r.code_rejected"
            )
        );
        Directory.Delete(folder, recursive: true);
    }
}
