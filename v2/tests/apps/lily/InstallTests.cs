using System.Diagnostics;
using System.Text.Json.Nodes;
using Shopper.Tests.Support;

namespace Shopper.Tests.Tills;

/// <summary>T04 for the program itself: an update goes in beside the old version, and a bad one changes nothing.</summary>
public sealed class InstallTests
{
    public InstallTests() => Assert.SkipUnless(OperatingSystem.IsLinux(), "Drives the Linux package.");

    [Fact]
    public async Task An_update_and_a_rollback_each_open_the_same_till_and_leave_its_data_alone()
    {
        await using var database = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        await using var enrolled = await TestTill.EnrolAsync(box, database, shop);
        await enrolled.ReadyAsync();
        using var till = new InstalledTill(await enrolled.LeaveAsync());
        var data = InstalledTill.Everything(till.Data);

        var first = await till.RealPackageAsync("2.0.0");
        await till.SucceedsAsync(Path.Combine(first, "shopper-till"), "install");
        Directory.Delete(first, recursive: true);
        Assert.Equal(["2.0.0"], till.Active);
        Assert.Equal(data, InstalledTill.Everything(till.Data));
        await OpensAsync(till, "2.0.0");

        var second = await till.RealPackageAsync("2.1.0");
        data = InstalledTill.Everything(till.Data);
        await till.SucceedsAsync(till.Launcher, "install", second);
        Assert.Equal(["2.1.0", "2.0.0"], till.Active);
        Assert.Equal(data, InstalledTill.Everything(till.Data));
        await OpensAsync(till, "2.1.0");

        data = InstalledTill.Everything(till.Data);
        await till.SucceedsAsync(till.Launcher, "rollback");
        Assert.Equal(["2.0.0", "2.1.0"], till.Active);
        Assert.Equal(data, InstalledTill.Everything(till.Data));
        await OpensAsync(till, "2.0.0");
    }

    [Theory]
    [InlineData("changed file")]
    [InlineData("missing file")]
    [InlineData("missing manifest")]
    [InlineData("cut-off manifest")]
    [InlineData("empty manifest")]
    [InlineData("no program")]
    [InlineData("another platform")]
    [InlineData("path outside")]
    [InlineData("rooted path")]
    [InlineData("version outside")]
    public async Task A_bad_update_is_refused_and_changes_no_installed_file(string fault)
    {
        using var till = new InstalledTill();
        await till.InstallAsync(await till.SmallPackageAsync("2.0.0"));
        await till.InstallAsync(await till.SmallPackageAsync("2.1.0"));
        var before = InstalledTill.Everything(till.App);
        var package = await till.SmallPackageAsync("2.2.0");
        Break(package, fault);

        Assert.NotEmpty(await till.RefusesAsync("install", package));

        Assert.Equal(before, InstalledTill.Everything(till.App));
        Assert.Equal("2.1.0\n", await till.SucceedsAsync(till.Launcher));
        await till.RollBackAsync();
        Assert.Equal("2.0.0\n", await till.SucceedsAsync(till.Launcher));
    }

    [Fact]
    public async Task An_install_killed_while_copying_leaves_the_old_version_and_can_be_repeated()
    {
        using var till = new InstalledTill();
        await till.InstallAsync(await till.SmallPackageAsync("2.0.0"));
        var before = InstalledTill.Everything(till.App);
        var package = await till.SmallPackageAsync("2.1.0");
        var whole = await File.ReadAllBytesAsync(Path.Combine(package, "manifest.json"));
        // Reading a pipe nobody writes to waits for ever, so the kill always lands in the middle of the copy.
        await till.SucceedsAsync("mkfifo", Path.Combine(package, "stuck"));
        InstalledTill.Edit(package, manifest => manifest["files"]!["stuck"] = new string('0', 64));

        using (var install = till.StartInstall(package))
        {
            var staged = Path.Combine(till.App, "staging", "shopper-till");
            await Until.TrueAsync(() => Task.FromResult(File.Exists(staged)));
            Assert.Contains("Another", await till.RefusesAsync("rollback"), StringComparison.Ordinal);
            install.Kill();
            await install.WaitForExitAsync();
        }

        Assert.True(Directory.Exists(Path.Combine(till.App, "staging")));
        Assert.Equal(before, Without(InstalledTill.Everything(till.App), "staging"));
        Assert.Equal("2.0.0\n", await till.SucceedsAsync(till.Launcher));
        File.Delete(Path.Combine(package, "stuck"));
        await File.WriteAllBytesAsync(Path.Combine(package, "manifest.json"), whole);
        await till.InstallAsync(package);
        Assert.Equal("2.1.0\n", await till.SucceedsAsync(till.Launcher));
        Assert.False(Directory.Exists(Path.Combine(till.App, "staging")));
    }

    [Fact]
    public async Task Installing_again_repairs_beside_the_damage_and_keeps_a_good_version_to_go_back_to()
    {
        using var till = new InstalledTill();
        await till.InstallAsync(await till.SmallPackageAsync("2.0.0"));
        var package = await till.SmallPackageAsync("2.1.0");
        await till.InstallAsync(package);
        await till.InstallAsync(package);
        Assert.Equal(["2.1.0", "2.0.0"], till.Active);

        await File.WriteAllTextAsync(Path.Combine(till.App, "versions", "2.1.0", "library.so"), "damaged");
        await till.InstallAsync(package);

        Assert.Equal(["2.1.0_2", "2.0.0"], till.Active);
        Assert.Equal("2.1.0\n", await till.SucceedsAsync(till.Launcher));
    }

    [Fact]
    public async Task A_rollback_with_nothing_good_to_go_back_to_changes_nothing()
    {
        using var till = new InstalledTill();
        await till.RefusesAsync("rollback");
        Assert.False(Directory.Exists(till.App));
        await till.InstallAsync(await till.SmallPackageAsync("2.0.0"));
        await till.RefusesAsync("rollback");
        await till.InstallAsync(await till.SmallPackageAsync("2.1.0"));
        File.Delete(Path.Combine(till.App, "versions", "2.0.0", "library.so"));
        await till.RefusesAsync("rollback");
        Assert.Equal(["2.1.0", "2.0.0"], till.Active);
    }

    [Fact]
    public async Task A_folder_holding_something_else_is_never_installed_into()
    {
        using var till = new InstalledTill();
        Directory.CreateDirectory(till.App);
        await File.WriteAllTextAsync(Path.Combine(till.App, "register.sqlite"), "somebody's till");
        var before = InstalledTill.Everything(till.App);
        await till.RefusesAsync("install", await till.SmallPackageAsync("2.0.0"));
        Assert.Equal(before, InstalledTill.Everything(till.App));
    }

    private static void Break(string package, string fault)
    {
        var (library, manifest) = (Path.Combine(package, "library.so"), Path.Combine(package, "manifest.json"));
        switch (fault)
        {
            case "changed file":
                File.WriteAllText(library, "2.2.1");
                break;
            case "missing file":
                File.Delete(library);
                break;
            case "missing manifest":
                File.Delete(manifest);
                break;
            case "cut-off manifest":
                File.WriteAllText(manifest, File.ReadAllText(manifest)[..^20]);
                break;
            case "empty manifest":
                File.WriteAllText(manifest, "{}");
                break;
            case "no program":
                InstalledTill.Edit(package, m => m["files"]!.AsObject().Remove("shopper-till"));
                break;
            case "another platform":
                InstalledTill.Edit(package, m => m["platform"] = "win-x64");
                break;
            case "version outside":
                InstalledTill.Edit(package, m => m["version"] = "../2.2.0");
                break;
            default:
                // The file is there and its hash is right: only where it would land is wrong.
                var path = fault == "rooted path" ? library : "../small-2.2.0/library.so";
                InstalledTill.Edit(package, m => m["files"]![path] = m["files"]!["library.so"]!.DeepClone());
                break;
        }
    }

    private static Dictionary<string, string> Without(IDictionary<string, string> files, string folder) =>
        files.Where(f => !f.Key.StartsWith($"{folder}/", StringComparison.Ordinal)).ToDictionary();

    private static async Task OpensAsync(InstalledTill till, string version)
    {
        var (script, shot) = (Path.Combine(till.App, "script.txt"), Path.Combine(till.App, "open.png"));
        await File.WriteAllTextAsync(script, $"wait \"Efua Mensah Cashier\" 20\nshot \"{shot}\"\nwait \"the end\" 60");
        using var window = till.Start(till.Launcher, "--headless", script);
        await Until.TrueAsync(() => Task.FromResult(File.Exists(shot) || window.HasExited), seconds: 40);
        var program = window.HasExited ? null : new FileInfo($"/proc/{window.Id}/exe").LinkTarget;
        window.Kill();
        await window.WaitForExitAsync();
        Assert.True(File.Exists(shot), await window.StandardOutput.ReadToEndAsync());
        Assert.Equal(Path.Combine(till.App, "versions", version, "shopper-till"), program);
        File.Delete(shot);
    }
}
