using System.Text.RegularExpressions;
using Shopper.Desktop.Registers;
using Shopper.Sync;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

/// <summary>Adding a till from the web page: one code, one till, managers only.</summary>
public sealed partial class TillCodeTests
{
    [Fact]
    public async Task A_managers_code_adds_one_till_and_a_cashier_cannot_get_one()
    {
        await using var database = await Database.EmptyAsync();
        await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        var branch = new { branchId = await database.OneAsync("SELECT id FROM branch") };

        using var cashier = new Browser(box.Address);
        await cashier.PostAsync("/sign-in", new { email = "efua@makola.test", password = "makola-cashier" });
        await cashier.PostAsync("/tills/code", branch);
        // Only the code of the first register, made by the fixture.
        Assert.Equal("1", await database.OneAsync("SELECT count(*) FROM device_enrollment"));

        using var manager = new Browser(box.Address);
        await manager.PostAsync("/sign-in", new { email = "yaw@makola.test", password = "makola-manager" });
        var page = await manager.PostAsync("/tills/code", branch);
        var code = Code().Match(page).Groups[1].Value;
        Assert.True(code.Length == 6, page);

        using var home = RegisterHome.Take(TestTill.NewFolder())!;
        await Enrolment.JoinAsync(home, box.Address, code, "Front till");
        using var second = RegisterHome.Take(TestTill.NewFolder())!;
        await Assert.ThrowsAsync<ServerRefused>(() => Enrolment.JoinAsync(second, box.Address, code, "Another"));
        Assert.Equal("1", await database.OneAsync("SELECT count(*) FROM device WHERE name = 'Front till'"));
    }

    [GeneratedRegex("\"code\":\"(\\d{6})\"")]
    private static partial Regex Code();
}
