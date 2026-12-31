using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

public sealed partial class PaymentExceptionTests
{
    [Fact]
    public async Task Only_a_reconciler_at_the_refunding_branch_can_record_one_manual_Hubtel_transfer()
    {
        await using var db = await Database.EmptyAsync();
        var orders = await OnlineOrders.OpenAsync(db);
        await using var box = await Box.StartAsync(db);
        var order = await orders.PlaceAsync(Ended);
        await RefundAsync(db, await PayAsync(db, order, "confirmed", "hubtel"), "refund_due");
        var id = await db.OneAsync("SELECT id FROM order_refund");
        var path = $"{Path}/{id}/record";
        var form = new { reference = "HUB-987654" };
        using var owner = await SignInAsync(box, "ama@makola.test", "makola-owner");
        using var cashier = await SignInAsync(box, "efua@makola.test", "makola-cashier");
        using var yaw = await SignInAsync(box, "yaw@makola.test", "makola-manager");
        await db.RunAsync(
            """
            INSERT INTO branch (org_id, store_id, name, code) SELECT org_id,store_id,'Kaneshie','BR02' FROM branch LIMIT 1;
            INSERT INTO member_branch (org_id, member_id, branch_id)
            SELECT m.org_id, m.id, b.id FROM member m JOIN "user" u ON u.id = m.user_id, branch b
            WHERE u.name = 'Yaw Boateng' AND b.name = 'Kaneshie'
            """
        );
        await cashier.PostAsync(path, form);
        await yaw.PostAsync(path, form);
        await owner.PostAsync(path, new { reference = "   " });
        await owner.PostAsync(path, form, forged: true);
        Assert.Equal("refund_due", await db.OneAsync("SELECT status FROM order_refund"));
        await owner.PostAsync(path, form);
        await owner.PostAsync(path, new { reference = "HUB-SECOND" });
        Assert.Equal("processed|HUB-987654", await db.OneAsync("SELECT status||'|'||provider_reference FROM order_refund"));
        Assert.Equal("1", await db.OneAsync("SELECT count(*) FROM audit_log WHERE command='order.refund.record'"));
        Assert.DoesNotContain(id, await owner.ReadAsync(Path));
    }
}
