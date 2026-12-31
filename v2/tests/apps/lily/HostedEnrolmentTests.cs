using CushtyUI;
using Shopper.Application.Registers;
using Shopper.Desktop.Features;
using Shopper.Desktop.Registers;
using Shopper.Persistence.Commands;
using Shopper.Tests.Support;

namespace Shopper.Tests.Tills;

public sealed class HostedEnrolmentTests
{
    [Fact]
    public async Task The_till_joins_the_named_shop_and_keeps_the_api_origin()
    {
        await using var db = await Database.EmptyAsync();
        var (shop, existing) = await DemoRegister.CreateAsync(db);
        const string other = "00000000-0000-7000-8000-000000000001";
        await db.RunAsync($"INSERT INTO org(id,name,slug) VALUES ('{other}','Other Shop','elsewhere')");
        var code = await new Enrollment(shop.Commands).IssueAsync(
            new CommandContext(existing.Scope.OrgId, "test"),
            existing.Scope.BranchId,
            default
        );
        await using var api = await Box.StartHostAsync(db, "poppy");
        var folder = TestTill.NewFolder();
        await Task
            .Factory.StartNew(
                () => JoinFromWindow(folder, new Uri(api.Address, "/shop/makola"), code.Code),
                TaskCreationOptions.LongRunning
            )
            .Unwrap();

        using var home = RegisterHome.Take(folder)!;
        var current = home.Read();
        Assert.NotNull(current);
        Assert.Equal(existing.Scope.OrgId, current.OrgId);
        Assert.Equal(api.Address, current.Server);
        Assert.Null(current.ServerCertificate);
    }

    private static Task JoinFromWindow(string folder, Uri address, string code)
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
        WindowTests.See(window, "Set up this till", Role.Button);
        window.Focus("Shop’s address");
        window.Type(address.AbsoluteUri);
        window.Focus("Code");
        window.Type(code);
        window.Focus("Name of this till");
        window.Type("Cloud till");
        window.Key(Keys.Enter);
        WindowTests.See(window, "Efua Mensah Cashier");
        WindowTests.NothingToTripOn(window);
        window.Close();
        return app.Closing;
    }
}
