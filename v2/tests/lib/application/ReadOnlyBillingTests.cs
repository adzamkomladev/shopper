using Shopper.Application.Catalogue;
using Shopper.Application.Checkout;
using Shopper.Application.Reports;
using Shopper.Contracts;
using Shopper.Domain;
using Shopper.Tests.Support;

namespace Shopper.Tests.Server;

public sealed class ReadOnlyBillingTests
{
    [Fact]
    public async Task Overdue_subscription_blocks_admin_changes_but_the_register_keeps_selling()
    {
        await using var database = await Database.EmptyAsync();
        var counter = await WebCounter.OpenAsync(database);
        var shop = new Shop(database);
        await counter.SignInAsync(shop, "Yaw Boateng", "1357");
        var org = counter.Cashier.OrgId;
        await database.RunAsync(
            $"INSERT INTO subscription(org_id,billing_day,next_invoice_on,status) VALUES ('{org}',1,current_date+1,'read_only')"
        );
        var product = Guid.Parse(await database.OneAsync("SELECT id FROM product WHERE sku='MILO-400'"));
        var context = counter.Cashier.Context("test");
        var refused = await Assert.ThrowsAsync<RuleException>(() =>
            new Prices(shop.Commands).SetAsync(context, product, new SetPriceRequest(700_000, "New price"), default)
        );
        Assert.Equal("FORBIDDEN", refused.Code);
        refused = await Assert.ThrowsAsync<RuleException>(() =>
            new StatementSchedule(shop.Commands).SetAsync(context, new StatementSettings("monthly", 1, ["email"], "0"), default)
        );
        Assert.Equal("FORBIDDEN", refused.Code);
        Assert.Equal("off", await database.OneAsync($"SELECT statement_schedule FROM org WHERE id='{org}'"));
        await counter.ScanAsync(WebCounter.Milo);
        Assert.NotNull(await counter.PayAsync(new Payment("cash", 700_000)));
        Assert.Equal("1", await database.OneAsync("SELECT count(*) FROM sale"));
    }
}
