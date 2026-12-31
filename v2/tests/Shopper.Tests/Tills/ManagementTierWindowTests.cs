using CushtyUI;
using Shopper.Desktop.Features;
using Shopper.Tests.Support;
using static Shopper.Tests.Tills.WindowTests;

namespace Shopper.Tests.Tills;

public sealed class ManagementTierWindowTests
{
    [Fact]
    public async Task Owner_adds_a_loyalty_tier_from_the_office_window()
    {
        await using var db = await Database.EmptyAsync();
        await DemoRegister.CreateAsync(db);
        await using var box = await Box.StartAsync(db);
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
                window.TypeInto("Email", "ama@makola.test");
                window.TypeInto("Password", "makola-owner");
                window.Key(Keys.Enter);
                See(window, "Loyalty tiers");
                window.Click("Loyalty tiers");
                See(window, "Add tier");
                window.Click("Add tier");
                window.TypeInto("Tier name", "Native Gold");
                window.TypeInto("Minimum annual spend", "5000.00");
                window.TypeInto("Earn rate (basis points)", "250");
                window.Key(Keys.Enter);
                See(window, "Add tier?", Role.Dialog);
                window.Key(Keys.Tab);
                window.Key(Keys.Enter);
                window.WaitFor(
                    () =>
                        db.OneAsync(
                                "SELECT count(*) FROM loyalty_tier WHERE name='Native Gold' AND min_spend=50000000 AND earn_bps=250"
                            )
                            .GetAwaiter()
                            .GetResult() == "1",
                    20,
                    "saved tier"
                );
                See(window, "Native Gold");
                window.Settle();
                window.Close();
                app.Closing.GetAwaiter().GetResult();
            },
            TaskCreationOptions.LongRunning
        );
        Directory.Delete(folder, recursive: true);
    }
}
