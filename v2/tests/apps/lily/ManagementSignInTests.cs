using CushtyUI;
using Shopper.Desktop.Features;
using Shopper.Tests.Support;
using static Shopper.Tests.Tills.WindowTests;

namespace Shopper.Tests.Tills;

public sealed class ManagementSignInTests
{
    [Fact]
    public async Task Owner_manages_a_shop_without_enrolling_a_till_or_opening_a_shift()
    {
        await using var database = await Database.EmptyAsync();
        await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        var shifts = await database.OneAsync("SELECT count(*) FROM shift");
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
                        Width = 1024,
                        Height = 700,
                        Fonts = fonts,
                    }
                );
                See(window, "Manage the shop instead");
                window.Key(Keys.D1, KeyModifiers.Ctrl);
                See(window, "Manage the shop");
                window.TypeInto("Shop’s address", box.Address.ToString());
                window.TypeInto("Email", "ama@makola.test");
                window.TypeInto("Password", "makola-owner");
                window.Click("Sign in");
                See(window, "Catalogue");
                See(window, "Add product");
                NothingToTripOn(window);
                window.Click("Journal");
                See(window, "Day");
                window.Click("Fiscal documents");
                See(window, "Day");
                window.Close();
                app.Closing.GetAwaiter().GetResult();
            },
            TaskCreationOptions.LongRunning
        );
        Assert.Equal(shifts, await database.OneAsync("SELECT count(*) FROM shift"));
    }
}
