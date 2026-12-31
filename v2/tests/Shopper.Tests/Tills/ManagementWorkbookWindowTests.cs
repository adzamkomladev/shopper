using CushtyUI;
using Shopper.Desktop.Features;
using Shopper.Tests.Support;
using static Shopper.Tests.Tills.WindowTests;

namespace Shopper.Tests.Tills;

public sealed class ManagementWorkbookWindowTests
{
    [Fact]
    public async Task Owner_imports_a_local_excel_workbook()
    {
        await using var database = await Database.EmptyAsync();
        await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        var folder = TestTill.NewFolder();
        var workbook = Path.Combine(AppContext.BaseDirectory, "fixtures", "office", "catalogue.xlsx");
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
                window.TypeInto("Spreadsheet rows", Path.Combine(AppContext.BaseDirectory, "fixtures", "office", "formula.xlsx"));
                window.Click("Check rows");
                See(window, "Paste formulas as values before importing the workbook.");
                window.Focus("Spreadsheet rows");
                window.Key(Keys.A, KeyModifiers.Ctrl);
                window.TypeInto("Spreadsheet rows", workbook);
                window.Click("Check rows");
                See(window, "1 to create, 0 to update, 0 unchanged. Nothing is saved until you import.");
                window.Click("Import products");
                window.WaitFor(
                    () =>
                        database.OneAsync("SELECT count(*) FROM product WHERE sku='OFFICE-XLSX'").GetAwaiter().GetResult() == "1",
                    20,
                    "workbook import"
                );
                window.Close();
                app.Closing.GetAwaiter().GetResult();
            },
            TaskCreationOptions.LongRunning
        );
        Assert.Equal(
            "125000",
            await database.OneAsync("SELECT amount FROM price WHERE product_id=(SELECT id FROM product WHERE sku='OFFICE-XLSX')")
        );
    }
}
