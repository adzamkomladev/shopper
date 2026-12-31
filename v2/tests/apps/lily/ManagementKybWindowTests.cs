using CushtyUI;
using Shopper.Desktop.Features;
using Shopper.Tests.Support;
using static Shopper.Tests.Tills.WindowTests;

namespace Shopper.Tests.Tills;

public sealed class ManagementKybWindowTests
{
    [Fact]
    public async Task Owner_submits_three_local_documents_for_business_verification()
    {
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
        var folder = TestTill.NewFolder();
        var files = Path.Combine(AppContext.BaseDirectory, "fixtures", "office");
        await Task.Factory.StartNew(
            () =>
            {
                using var fonts = FontLibrary.CreateDefault();
                var app = new TillApp(folder, Path.Combine(folder, "no-older-till"));
                using var window = new HeadlessHost(
                    app,
                    new HeadlessOptions
                    {
                        Width = 1024,
                        Height = 700,
                        Fonts = fonts,
                    }
                );
                See(window, "Manage the shop instead");
                window.Key(Keys.D1, KeyModifiers.Ctrl);
                window.TypeInto("Shop’s address", box.Address.ToString());
                window.TypeInto("Email", "ama@makola.test");
                window.TypeInto("Password", "makola-owner");
                window.Click("Sign in");
                See(window, "Business verification");
                window.Click("Business verification");
                See(window, "Submit for review");
                window.Click("Submit for review");
                window.TypeInto("Registered name", "Test Market");
                window.TypeInto("Registration number", "CS123456");
                window.TypeInto("Business TIN", "C0012345678");
                window.TypeInto("Account or wallet number", "0123456789");
                window.TypeInto("Director name", "Ama Mensah");
                window.TypeInto("Ghana Card number", "GHA-123456789-0");
                window.TypeInto("Card expires on", "2035-01-01");
                window.TypeInto("Registration certificate", Path.Combine(files, "registration.pdf"));
                window.TypeInto("TIN certificate", Path.Combine(files, "tin.pdf"));
                window.TypeInto("Director Ghana Card", Path.Combine(files, "card.pdf"));
                window.Click("Continue");
                See(window, "Submit for review?");
                window.Click("Submit for review");
                window.WaitFor(
                    () =>
                        database
                            .OneAsync("SELECT count(*) FROM kyb_case WHERE status IN ('submitted','in_review')")
                            .GetAwaiter()
                            .GetResult() == "1",
                    20,
                    "business verification submission"
                );
                window.Close();
                app.Closing.GetAwaiter().GetResult();
            },
            TaskCreationOptions.LongRunning
        );
    }
}
