using Shopper.Application.Checkout;
using Shopper.Sync;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

public sealed class ManagementReportTests
{
    [Fact]
    public async Task Product_report_reads_the_quantity_of_a_real_sale()
    {
        await using var database = await Database.EmptyAsync();
        var counter = await WebCounter.OpenAsync(database);
        await counter.ScanAsync(WebCounter.Milo);
        await counter.PayAsync(new Payment("cash", 700_000));
        await using var box = await Box.StartAsync(database);
        using var client = new ShopClient(box.Address, new ServerTrust(null));
        var owner = await client.ManageAsync("ama@makola.test", "makola-owner", "");
        var report = await client.DeskAsync("products", "MILO-400", "", 0, owner.Token);
        var product = Assert.Single(report.Rows);
        Assert.Contains("MILO-400", product.Detail);
        Assert.Contains("1 sales", product.Detail);
        Assert.Equal("1 each", product.Amount);
        var branch = Assert.Single((await client.DeskAsync("reports", "", "", 0, owner.Token)).Rows);
        Assert.Contains(counter.Cashier.Register.DeviceId.ToString(), branch.Detail);
    }
}
