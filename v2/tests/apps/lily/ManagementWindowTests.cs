using CushtyUI;
using Shopper.Tests.Support;
using static Shopper.Tests.Tills.WindowTests;

namespace Shopper.Tests.Tills;

/// <summary>A manager can reach shop management without losing a sale in progress.</summary>
public sealed class ManagementWindowTests
{
    [Fact]
    public async Task Management_is_available_from_the_till_and_returning_preserves_the_basket()
    {
        await using var database = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        await using var till = await TestTill.EnrolAsync(box, database, shop);
        await till.ReadyAsync("Yaw Boateng", "1357");
        var folder = await till.LeaveAsync();
        await OnItsThread(folder, "Yaw Boateng Admin", "1357", window =>
        {
            window.Type("6034000120024");
            window.Key(Keys.Enter);
            See(window, "Remove Milo tin 400 g");
            See(window, "Management");
            window.Key(Keys.D1, KeyModifiers.Ctrl);
            NothingToTripOn(window);
            window.Key(Keys.D2, KeyModifiers.Ctrl);
            See(window, "Remove Milo tin 400 g");
        });
    }

    [Fact]
    public async Task Cashier_without_management_permissions_cannot_open_it_by_key()
    {
        await using var database = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(database);
        foreach (
            var permission in new[]
            {
                "product.write",
                "product.read",
                "customer.read",
                "stock.read",
                "order.read",
                "report.read",
            }
        )
            await database.RevokeAsync(permission);
        await using var box = await Box.StartAsync(database);
        await using var till = await TestTill.EnrolAsync(box, database, shop);
        await till.ReadyAsync();
        var folder = await till.LeaveAsync();
        await OnItsThread(folder, "Efua Mensah Cashier", "1234", window =>
        {
            Assert.Empty(window.FindAll("Management", Role.Tab));
            window.Key(Keys.D1, KeyModifiers.Ctrl);
            window.Settle();
            See(window, "Ready for the next customer");
            Assert.Empty(window.FindAll("Add product"));
        });
    }

    [Fact]
    public async Task Cashier_with_customer_read_can_open_management_without_product_or_stock_rights()
    {
        await using var database = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(database);
        foreach (var permission in new[] { "product.write", "product.read", "stock.read", "order.read", "report.read" })
            await database.RevokeAsync(permission);
        await database.GrantAsync("customer.read");
        await using var box = await Box.StartAsync(database);
        await using var till = await TestTill.EnrolAsync(box, database, shop);
        await till.ReadyAsync();
        var folder = await till.LeaveAsync();
        await OnItsThread(folder, "Efua Mensah Cashier", "1234", window =>
        {
            See(window, "Management");
            window.Key(Keys.D1, KeyModifiers.Ctrl);
            See(window, "Customers");
            Assert.Empty(window.FindAll("Add product"));
        });
    }
}
