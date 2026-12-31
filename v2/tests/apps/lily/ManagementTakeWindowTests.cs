using CushtyUI;
using Shopper.Contracts;
using Shopper.Desktop.Features;
using Shopper.Sync;
using Shopper.Tests.Support;
using static Shopper.Tests.Tills.WindowTests;

namespace Shopper.Tests.Tills;

public sealed class ManagementTakeWindowTests
{
    [Fact]
    public async Task Owner_counts_a_shared_sheet_in_the_native_window()
    {
        await using var db = await Database.EmptyAsync();
        await DemoRegister.CreateAsync(db);
        await db.RunAsync("UPDATE product SET archived_at=now() WHERE sku <> 'MILO-400'");
        await using var box = await Box.StartAsync(db);
        using var client = new ShopClient(box.Address, new ServerTrust(null));
        var owner = await client.ManageAsync("ama@makola.test", "makola-owner", "");
        var start = (await client.DeskAsync("takes", "", "", 0, owner.Token)).Actions.Single(x => x.Key == "start");
        var values = start.Fields.ToDictionary(x => x.Key, x => x.Value);
        values["branch"] = await db.OneAsync("SELECT id FROM branch LIMIT 1");
        values["category"] = "";
        await client.SubmitAsync(new DeskEdit("takes", "start", Guid.CreateVersion7(), "", "", values), owner.Token);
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
                window.TypeInto("Shop’s address", box.Address.ToString());
                window.TypeInto("Email", "ama@makola.test");
                window.TypeInto("Password", "makola-owner");
                window.Click("Sign in");
                See(window, "Count sheets");
                window.Click("Count sheets");
                See(window, "Record count Milo tin 400 g");
                window.Click("Record count Milo tin 400 g");
                window.TypeInto("Counted quantity", "2");
                window.Key(Keys.Enter);
                window.WaitFor(
                    () =>
                        db.OneAsync("SELECT count(*) FROM stock_take_line WHERE counted_thousandths=2000")
                            .GetAwaiter()
                            .GetResult() == "1",
                    20,
                    "recorded count"
                );
                NothingToTripOn(window);
                window.Close();
                app.Closing.GetAwaiter().GetResult();
            },
            TaskCreationOptions.LongRunning
        );
        Assert.Equal("0", await db.OneAsync("SELECT count(*) FROM stock_movement"));
    }
}
