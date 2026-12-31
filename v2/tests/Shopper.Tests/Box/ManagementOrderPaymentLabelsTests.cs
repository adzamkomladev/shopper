using Shopper.Sync;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

public sealed class ManagementOrderPaymentLabelsTests
{
    [Fact]
    public async Task Same_payment_refunds_show_their_reason_and_refund_identity()
    {
        await using var db = await Database.EmptyAsync();
        var orders = await OnlineOrders.OpenAsync(db);
        var order = await orders.PlaceAsync(TimeSpan.FromHours(-1));
        var payment = Guid.CreateVersion7();
        var shortage = Guid.CreateVersion7();
        var cancel = Guid.CreateVersion7();
        await db.RunAsync(
            $"""
            INSERT INTO order_payment (id,org_id,order_id,provider,provider_reference,method,network,phone,amount,status,confirmed_at)
            SELECT '{payment}',org_id,id,'hubtel','PAYMENT-REFERENCE','momo','mtn','0241234567',1378000,'confirmed',now() FROM online_order WHERE id='{order}';
            INSERT INTO order_refund (id,org_id,order_payment_id,amount,reason,status,created_at)
            SELECT '{shortage}',org_id,id,689000,'short_pick','refund_due',now() FROM order_payment WHERE id='{payment}';
            INSERT INTO order_refund (id,org_id,order_payment_id,amount,reason,status,created_at)
            SELECT '{cancel}',org_id,id,689000,'cancelled','refund_due',now() FROM order_payment WHERE id='{payment}'
            """
        );
        await using var box = await Box.StartAsync(db);
        using var client = new ShopClient(box.Address, new ServerTrust(null));
        var owner = await client.ManageAsync("ama@makola.test", "makola-owner", "");
        var rows = (await client.DeskAsync("order-payments", "", "", 0, owner.Token)).Rows;
        var shortRow = Assert.Single(rows, row => row.Id == shortage.ToString());
        var cancelRow = Assert.Single(rows, row => row.Id == cancel.ToString());
        Assert.Contains(shortage.ToString()[..8], shortRow.Detail, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(cancel.ToString()[..8], cancelRow.Detail, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("short", shortRow.Detail, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("cancel", cancelRow.Detail, StringComparison.OrdinalIgnoreCase);
        Assert.NotEqual(shortRow.Detail, cancelRow.Detail);
        Assert.Contains(shortage.ToString(), shortRow.Title, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(cancel.ToString(), cancelRow.Title, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("short", shortRow.Title, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("cancel", cancelRow.Title, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("68.90", shortRow.Title);
        Assert.Contains("68.90", cancelRow.Title);
    }

    [Theory]
    [InlineData("not_accepted")]
    [InlineData("not_fulfilled")]
    [InlineData("uncollected")]
    public async Task A_pending_legacy_refund_takes_priority_over_a_processed_short_pick(string reason)
    {
        await using var db = await Database.EmptyAsync();
        var orders = await OnlineOrders.OpenAsync(db);
        var order = await orders.PlaceAsync(TimeSpan.FromHours(-1));
        var payment = Guid.CreateVersion7();
        await db.RunAsync(
            $"""
            INSERT INTO order_payment (id,org_id,order_id,provider,method,network,phone,amount,status,confirmed_at)
            SELECT '{payment}',org_id,id,'paystack','momo','mtn','0241234567',1378000,'confirmed',now() FROM online_order WHERE id='{order}';
            INSERT INTO order_refund (org_id,order_payment_id,amount,reason,status)
            SELECT org_id,id,689000,'short_pick','processed' FROM order_payment WHERE id='{payment}';
            INSERT INTO order_refund (org_id,order_payment_id,amount,reason,status)
            SELECT org_id,id,689000,'{reason}','pending' FROM order_payment WHERE id='{payment}'
            """
        );
        await using var box = await Box.StartAsync(db);
        using var client = new ShopClient(box.Address, new ServerTrust(null));
        var owner = await client.ManageAsync("ama@makola.test", "makola-owner", "");
        var row = Assert.Single((await client.DeskAsync("orders", "", "", 0, owner.Token)).Rows, item =>
            item.Id == order.ToString()
        );
        Assert.Contains("Refund queued", row.Detail, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Refund processed", row.Detail, StringComparison.OrdinalIgnoreCase);
    }
}
