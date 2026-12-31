using CushtyUI;
using Shopper.Application.Archives;
using Shopper.Desktop.Features;
using Shopper.Persistence.Commands;
using Shopper.Sync;
using Shopper.Tests.Server;
using Shopper.Tests.Support;
using static Shopper.Tests.Tills.WindowTests;

namespace Shopper.Tests.Tills;

public sealed class ManagementExportWindowTests
{
    [Fact]
    public async Task Owner_saves_an_archive_without_overwriting_an_existing_file_and_can_retry()
    {
        await using var database = await Database.EmptyAsync();
        await DemoRegister.CreateAsync(database);
        var org = Guid.Parse(await database.OneAsync("SELECT id FROM org"));
        var owner = Guid.Parse(await database.OneAsync("SELECT id FROM \"user\" WHERE email='ama@makola.test'"));
        var job = Guid.CreateVersion7();
        var exports = new ArchiveExports(new CommandRunner(database.Source, new NoJobs()), database.Source);
        var context = new CommandContext(org, "test") { ActorId = owner };
        await exports.RequestAsync(context, job, default);
        Assert.Equal("inventoried", await exports.AttemptAsync(context, job, 1, default));
        await using var box = await Box.StartAsync(database);
        using var client = new ShopClient(box.Address, new ServerTrust(null));
        var ownerLogin = await client.ManageAsync("ama@makola.test", "makola-owner", "");
        var title = Assert
            .Single((await client.DeskAsync("exports", "", "", 0, ownerLogin.Token)).Rows, row => row.Id == job.ToString())
            .Title;
        var folder = TestTill.NewFolder();
        var existing = Path.Combine(folder, "existing.shopper");
        var saved = Path.Combine(folder, "export.shopper");
        await File.WriteAllTextAsync(existing, "keep this");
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
                See(window, "Exports");
                window.Click("Exports");
                See(window, $"Download archive {title}");
                window.Click($"Download archive {title}");
                window.TypeInto("Save path", existing);
                window.Click("Save archive");
                See(window, "That file already exists. Shopper never replaces a file. Choose another name.");
                Assert.Equal("keep this", File.ReadAllText(existing));
                window.Focus("Save path");
                window.Key(Keys.A, KeyModifiers.Ctrl);
                window.TypeInto("Save path", saved);
                window.Click("Save archive");
                window.WaitFor(() => File.Exists(saved), 20, "archive download");
                window.Close();
                app.Closing.GetAwaiter().GetResult();
            },
            TaskCreationOptions.LongRunning
        );
        using var zip = System.IO.Compression.ZipFile.OpenRead(saved);
        Assert.NotNull(zip.GetEntry("manifest.json"));
        Assert.NotNull(zip.GetEntry("manifest.sig"));
    }
}
