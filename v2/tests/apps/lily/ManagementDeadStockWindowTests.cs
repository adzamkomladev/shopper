using CushtyUI;
using Shopper.Desktop.Features;
using Shopper.Tests.Support;
using static Shopper.Tests.Tills.WindowTests;

namespace Shopper.Tests.Tills;

public sealed class ManagementDeadStockWindowTests
{
    [Fact]
    public async Task Owner_can_choose_the_dead_stock_day_and_period()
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
                See(window, "Dead stock");
                window.Click("Dead stock");
                See(window, "As of");
                See(window, "Days without sales");
                See(window, "30 days");
                See(window, "60 days");
                See(window, "90 days");
                window.Close();
                app.Closing.GetAwaiter().GetResult();
            },
            TaskCreationOptions.LongRunning
        );
        Directory.Delete(folder, recursive: true);
    }
}
