using CushtyUI;
using Shopper.Desktop.Features;
using Shopper.Tests.Support;
using static Shopper.Tests.Tills.WindowTests;

namespace Shopper.Tests.Tills;

public sealed class ManagementImportWindowTests
{
    [Fact]
    public async Task Owner_checks_and_imports_pasted_product_rows()
    {
        await using var database = await Database.EmptyAsync();
        await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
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
                See(window, "Import products");
                window.Click("Import products");
                See(window, "Spreadsheet rows");
                window.TextInput.Clipboard = "SKU,Name,Selling Price,Tax Class\nM100,Mango,9.25,standard";
                window.Focus("Spreadsheet rows");
                window.Key(Keys.V, KeyModifiers.Ctrl);
                window.Click("Check rows");
                See(window, "1 to create, 0 to update, 0 unchanged. Nothing is saved until you import.");
                See(window, "Import products");
                window.Click("Import products");
                window.WaitFor(
                    () => database.OneAsync("SELECT count(*) FROM product WHERE sku='M100'").GetAwaiter().GetResult() == "1",
                    20,
                    "product import"
                );
                window.Close();
                app.Closing.GetAwaiter().GetResult();
            },
            TaskCreationOptions.LongRunning
        );
        Assert.Equal(
            "92500",
            await database.OneAsync("SELECT amount FROM price WHERE product_id=(SELECT id FROM product WHERE sku='M100')")
        );
    }
}
