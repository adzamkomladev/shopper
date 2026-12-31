using Shopper.Contracts;
using Shopper.Sync;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

public sealed class ManagementOrderPaymentTests
{
    [Fact]
    public async Task Reconciler_sees_payment_exceptions_and_records_one_Hubtel_transfer_once()
    {
        await using var db = await Database.EmptyAsync();
        var orders = await OnlineOrders.OpenAsync(db);
        var firstOrder = await orders.PlaceAsync(TimeSpan.FromHours(-1));
        var secondOrder = await orders.PlaceAsync(TimeSpan.FromHours(-1));
        var firstPayment = Guid.CreateVersion7();
        var secondPayment = Guid.CreateVersion7();
        var due = Guid.CreateVersion7();
        var duplicate = Guid.CreateVersion7();
        var failed = Guid.CreateVersion7();
        var pending = Guid.CreateVersion7();
        var charge = Guid.CreateVersion7();
        await db.RunAsync(
            $"""
            INSERT INTO order_payment (id,org_id,order_id,provider,method,network,phone,amount,status,confirmed_at)
            SELECT '{firstPayment}',org_id,id,'hubtel','momo','mtn','0241234567',1378000,'confirmed',now() FROM online_order WHERE id='{firstOrder}';
            INSERT INTO order_payment (id,org_id,order_id,provider,method,network,phone,amount,status,confirmed_at)
            SELECT '{secondPayment}',org_id,id,'hubtel','momo','mtn','0241234567',689000,'confirmed',now() FROM online_order WHERE id='{secondOrder}';
            INSERT INTO order_payment (id,org_id,order_id,provider,method,network,phone,amount,status)
            SELECT '{charge}',org_id,id,'paystack','momo','mtn','0241234567',689000,'expired' FROM online_order WHERE id='{firstOrder}';
            INSERT INTO order_refund (id,org_id,order_payment_id,amount,reason,status)
            SELECT '{due}',org_id,id,689000,'short_pick','refund_due' FROM order_payment WHERE id='{firstPayment}';
            INSERT INTO order_refund (id,org_id,order_payment_id,amount,reason,status)
            SELECT '{duplicate}',org_id,id,689000,'cancelled','refund_due' FROM order_payment WHERE id='{secondPayment}';
            INSERT INTO order_refund (id,org_id,order_payment_id,amount,reason,status)
            SELECT '{failed}',org_id,id,689000,'cancelled','failed' FROM order_payment WHERE id='{firstPayment}';
            INSERT INTO order_refund (id,org_id,order_payment_id,amount,reason,status)
            SELECT '{pending}',org_id,id,689000,'late_payment','pending' FROM order_payment WHERE id='{secondPayment}'
            """
        );
        await using var box = await Box.StartAsync(db);
        using var client = new ShopClient(box.Address, new ServerTrust(null));
        var owner = await client.ManageAsync("ama@makola.test", "makola-owner", "");
        var view = await client.DeskAsync("order-payments", "", "", 0, owner.Token);
        Assert.Contains(view.Sections, section => section.Value == "order-payments" && section.Label == "Order payments");
        var row = Assert.Single(view.Rows, item => item.Id == due.ToString());
        var other = Assert.Single(view.Rows, item => item.Id == duplicate.ToString());
        Assert.Contains(view.Rows, item => item.Id == failed.ToString());
        Assert.Contains(view.Rows, item => item.Id == pending.ToString());
        Assert.Contains(view.Rows, item => item.Id == charge.ToString());
        Assert.DoesNotContain(view.Rows.Single(item => item.Id == failed.ToString()).Actions, action => action.Key == "record");
        Assert.DoesNotContain(view.Rows.Single(item => item.Id == pending.ToString()).Actions, action => action.Key == "record");
        Assert.DoesNotContain(view.Rows.Single(item => item.Id == charge.ToString()).Actions, action => action.Key == "record");
        Assert.Contains(Assert.Single(row.Actions, action => action.Key == "record").Fields, field => field.Key == "reference");
        DeskEdit Record(DeskRow item, string reference) =>
            new("order-payments", "record", Guid.CreateVersion7(), item.Id, item.Version, new() { ["reference"] = reference });
        await Assert.ThrowsAsync<ServerRefused>(() => client.SubmitAsync(Record(row, ""), owner.Token));
        var edit = Record(row, "HUB-987654");
        await client.SubmitAsync(edit, owner.Token);
        await client.SubmitAsync(edit, owner.Token);
        await Assert.ThrowsAsync<ServerRefused>(() => client.SubmitAsync(Record(other, "HUB-987654"), owner.Token));
        Assert.Equal(
            "processed|HUB-987654",
            await db.OneAsync($"SELECT status||'|'||provider_reference FROM order_refund WHERE id='{due}'")
        );
        Assert.Equal("refund_due", await db.OneAsync($"SELECT status FROM order_refund WHERE id='{duplicate}'"));
        Assert.Equal(
            "1",
            await db.OneAsync($"SELECT count(*) FROM audit_log WHERE command='order.refund.record' AND entity_id='{due}'")
        );
    }

    [Fact]
    public async Task Reconciliation_requires_permission_and_the_refunds_branch()
    {
        await using var db = await Database.EmptyAsync();
        var orders = await OnlineOrders.OpenAsync(db);
        var order = await orders.PlaceAsync(TimeSpan.FromHours(-1));
        var payment = Guid.CreateVersion7();
        var refund = Guid.CreateVersion7();
        await db.RunAsync(
            $"""
            INSERT INTO order_payment (id,org_id,order_id,provider,method,network,phone,amount,status,confirmed_at)
            SELECT '{payment}',org_id,id,'hubtel','momo','mtn','0241234567',689000,'confirmed',now() FROM online_order WHERE id='{order}';
            INSERT INTO order_refund (id,org_id,order_payment_id,amount,reason,status)
            SELECT '{refund}',org_id,id,689000,'cancelled','refund_due' FROM order_payment WHERE id='{payment}';
            INSERT INTO branch (org_id,store_id,name,code)
            SELECT org_id,store_id,'Kaneshie','BR02' FROM branch WHERE name='Makola Junction';
            INSERT INTO member_branch (org_id,member_id,branch_id)
            SELECT m.org_id,m.id,b.id FROM member m JOIN "user" u ON u.id=m.user_id JOIN branch b ON b.org_id=m.org_id
            WHERE u.email='yaw@makola.test' AND b.name='Kaneshie'
            """
        );
        await using var box = await Box.StartAsync(db);
        using var client = new ShopClient(box.Address, new ServerTrust(null));
        var owner = await client.ManageAsync("ama@makola.test", "makola-owner", "");
        var manager = await client.ManageAsync("yaw@makola.test", "makola-manager", "");
        var cashier = await client.ManageAsync("efua@makola.test", "makola-cashier", "");
        var row = Assert.Single((await client.DeskAsync("order-payments", "", "", 0, owner.Token)).Rows, item =>
            item.Id == refund.ToString()
        );
        var edit = new DeskEdit(
            "order-payments",
            "record",
            Guid.CreateVersion7(),
            row.Id,
            row.Version,
            new() { ["reference"] = "HUB-123456" }
        );
        Assert.DoesNotContain((await client.DeskAsync("order-payments", "", "", 0, manager.Token)).Rows, item =>
            item.Id == refund.ToString()
        );
        await Assert.ThrowsAsync<ServerRefused>(() => client.SubmitAsync(edit, manager.Token));
        await Assert.ThrowsAsync<ServerRefused>(() => client.DeskAsync("order-payments", "", "", 0, cashier.Token));
        await Assert.ThrowsAsync<ServerRefused>(() => client.SubmitAsync(edit, cashier.Token));
        await db.RevokeAsync("payment.reconcile");
        await Assert.ThrowsAsync<ServerRefused>(() => client.DeskAsync("order-payments", "", "", 0, owner.Token));
        await Assert.ThrowsAsync<ServerRefused>(() => client.SubmitAsync(edit, owner.Token));
        Assert.Equal("refund_due", await db.OneAsync($"SELECT status FROM order_refund WHERE id='{refund}'"));
        Assert.Equal(
            "0",
            await db.OneAsync($"SELECT count(*) FROM audit_log WHERE command='order.refund.record' AND entity_id='{refund}'")
        );
    }
}
