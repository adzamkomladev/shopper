using Shopper.Desktop.Storage;
using Shopper.Tests.Support;

namespace Shopper.Tests.Tills;

public sealed partial class PublishedTillTests
{
    [Fact]
    public async Task Starting_the_installed_till_twice_adopts_the_encrypted_profile_and_sends_its_queue_once()
    {
        Assert.SkipWhen(Published is null, "Set SHOPPER_TILL to a published till.");
        Assert.SkipUnless(OperatingSystem.IsLinux(), "The recorded profile uses Electron's Linux storage.");
        await using var database = await Database.CreateAsync();
        await using var box = await Box.StartAsync(database);
        using var older = new OlderProfile(box.Address);
        var folder = TestTill.NewFolder();
        var home = Path.Combine(folder, "till");
        var retained = OlderProfile.Everything(older.Database);
        Assert.Equal("19", await database.OneAsync("SELECT count(*) FROM sale"));
        try
        {
            using (var app = Start(folder, "wait \"nothing by this name, the till is killed here\" 90", home, older.Folder))
            {
                await Until.TrueAsync(
                    async () => await database.OneAsync("SELECT count(*) FROM sale") == "20",
                    () => Said(app),
                    seconds: 40
                );
                app.Kill();
                await app.WaitForExitAsync();
            }
            Assert.False(File.Exists(Path.Combine(older.Folder, "register.json")));
            Assert.True(File.Exists(Path.Combine(older.Folder, "register.json.moved-to-v2")));
            Assert.Equal(retained["outbox"], OlderProfile.Everything(older.Database)["outbox"]);
            var ready = Path.Combine(folder, "ready.png");
            using (
                var again = Start(
                    folder,
                    $"wait \"Who is at the till?\" 20\nshot {ready}\nwait \"waiting for the upload\" 90",
                    home,
                    older.Folder
                )
            )
            {
                await Until.TrueAsync(
                    () =>
                    {
                        if (!File.Exists(ready))
                            return Task.FromResult(false);
                        using var db = LocalStore.Connect(Path.Combine(home, "register.sqlite"), OlderProfile.Key);
                        return Task.FromResult(TestTill.Rows(db, "SELECT count(*) FROM outbox").Single() == "0");
                    },
                    () => Said(again),
                    seconds: 40
                );
                again.Kill();
                await again.WaitForExitAsync();
            }
            await using var till = await TestTill.OpenAsync(home);
            Assert.Equal(Golden.Id("deviceId"), till.Till.Register.DeviceId);
            Assert.Equal("20", await till.OneAsync("SELECT receipt_last_used FROM till_state"));
            Assert.Equal("open", await till.OneAsync("SELECT status FROM shift"));
            Assert.Equal(retained["sale_draft"], (await till.Till.Store.ReadAsync(OlderProfile.Everything))["sale_draft"]);
            Assert.Equal("0", await till.OneAsync("SELECT count(*) FROM outbox"));
            await till.Till.SyncOnceAsync();
            Assert.Equal("20", await database.OneAsync("SELECT count(*) FROM sale"));
            Assert.Equal("0", await database.OneAsync("SELECT sum(amount) FROM journal_line"));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
