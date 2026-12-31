using System.Net;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

public sealed class OrderRefundReconciliationTests
{
    [Theory]
    [InlineData("not_accepted")]
    [InlineData("not_fulfilled")]
    [InlineData("uncollected")]
    public async Task Signed_provider_callback_settles_a_legacy_timeout_refund(string reason)
    {
        await using var db = await Database.EmptyAsync();
        var orders = await OnlineOrders.OpenAsync(db);
        var order = await orders.PlaceAsync(TimeSpan.FromHours(-1));
        var payment = Guid.CreateVersion7();
        var refund = Guid.CreateVersion7();
        await db.RunAsync(
            $"""
            INSERT INTO order_payment (id,org_id,order_id,provider,provider_reference,method,phone,amount,status,confirmed_at)
            SELECT '{payment}',org_id,id,'paystack','{payment}','card','0241234567',689000,'confirmed',now() FROM online_order WHERE id='{order}';
            INSERT INTO order_refund (id,org_id,order_payment_id,amount,reason,status,provider_reference)
            SELECT '{refund}',org_id,id,amount,'{reason}','requested','43' FROM order_payment WHERE id='{payment}';
            INSERT INTO workflow_run(org_id,instance_id,business_key,type,current_step,status)
            SELECT org_id,'{order}','{order}','online-order','legacy','waiting' FROM online_order WHERE id='{order}'
            """
        );
        using var provider = new FakePaystack();
        await using var box = await Box.StartAsync(db, provider.Address);
        var wrong = FakePaystack.Event(
            "refund.processed",
            $$"""{"transaction_reference":"{{payment}}","amount":6890,"currency":"GHS","id":44}"""
        );
        using (
            var other = new HttpRequestMessage(HttpMethod.Post, "/api/webhooks/paystack")
            {
                Content = new ByteArrayContent(wrong.Body),
            }
        )
        {
            other.Headers.Add(wrong.Header, wrong.Value);
            Assert.Equal(HttpStatusCode.OK, (await box.Http.SendAsync(other)).StatusCode);
        }
        Assert.Equal("requested", await db.OneAsync($"SELECT status FROM order_refund WHERE id='{refund}'"));
        var signed = FakePaystack.Event(
            "refund.processed",
            $$"""{"transaction_reference":"{{payment}}","amount":6890,"currency":"GHS","id":43}"""
        );
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/webhooks/paystack")
        {
            Content = new ByteArrayContent(signed.Body),
        };
        request.Headers.Add(signed.Header, signed.Value);
        Assert.Equal(HttpStatusCode.OK, (await box.Http.SendAsync(request)).StatusCode);
        Assert.Equal("processed", await db.OneAsync($"SELECT status FROM order_refund WHERE id='{refund}'"));
        Assert.Equal(
            "v1|legacy|waiting",
            await db.OneAsync(
                $"SELECT concat_ws('|',coalesce(engine,'v1'),current_step,status) FROM workflow_run WHERE instance_id='{order}'"
            )
        );
        Assert.Equal(
            "1",
            await db.OneAsync($"SELECT count(*) FROM audit_log WHERE command='order.refund.result' AND entity_id='{refund}'")
        );
    }

    [Fact]
    public async Task One_Hubtel_transfer_reference_cannot_clear_two_equal_refund_debts()
    {
        await using var db = await Database.EmptyAsync();
        var orders = await OnlineOrders.OpenAsync(db);
        var order = await orders.PlaceAsync(TimeSpan.FromHours(-1));
        var payment = Guid.CreateVersion7();
        var first = Guid.CreateVersion7();
        var second = Guid.CreateVersion7();
        await db.RunAsync(
            $"""
            INSERT INTO order_payment (id,org_id,order_id,provider,method,network,phone,amount,status,confirmed_at)
            SELECT '{payment}',org_id,id,'hubtel','momo','mtn','0241234567',1378000,'confirmed',now() FROM online_order WHERE id='{order}';
            INSERT INTO order_refund (id,org_id,order_payment_id,amount,reason,status)
            SELECT '{first}',org_id,id,689000,'short_pick','refund_due' FROM order_payment WHERE id='{payment}';
            INSERT INTO order_refund (id,org_id,order_payment_id,amount,reason,status)
            SELECT '{second}',org_id,id,689000,'cancelled','refund_due' FROM order_payment WHERE id='{payment}'
            """
        );
        await using var box = await Box.StartAsync(db);
        using var owner = new Browser(box.Address);
        await owner.PostAsync("/sign-in", new { email = "ama@makola.test", password = "makola-owner" });
        await owner.PostAsync($"/manage/payments/{first}/record", new { reference = "HUB-987654" });
        await owner.PostAsync($"/manage/payments/{second}/record", new { reference = "HUB-987654" });
        Assert.Equal(
            "processed|HUB-987654",
            await db.OneAsync($"SELECT status||'|'||provider_reference FROM order_refund WHERE id='{first}'")
        );
        Assert.Equal("refund_due", await db.OneAsync($"SELECT status FROM order_refund WHERE id='{second}'"));
        Assert.Equal("1", await db.OneAsync("SELECT count(*) FROM audit_log WHERE command='order.refund.record'"));
    }

    [Fact]
    public async Task One_Hubtel_transfer_reference_cannot_clear_refunds_on_different_payments()
    {
        await using var db = await Database.EmptyAsync();
        var orders = await OnlineOrders.OpenAsync(db);
        var firstOrder = await orders.PlaceAsync(TimeSpan.FromHours(-1));
        var secondOrder = await orders.PlaceAsync(TimeSpan.FromHours(-1));
        var firstPayment = Guid.CreateVersion7();
        var secondPayment = Guid.CreateVersion7();
        var first = Guid.CreateVersion7();
        var second = Guid.CreateVersion7();
        await db.RunAsync(
            $"""
            INSERT INTO order_payment (id,org_id,order_id,provider,method,network,phone,amount,status,confirmed_at)
            SELECT '{firstPayment}',org_id,id,'hubtel','momo','mtn','0241234567',689000,'confirmed',now() FROM online_order WHERE id='{firstOrder}';
            INSERT INTO order_payment (id,org_id,order_id,provider,method,network,phone,amount,status,confirmed_at)
            SELECT '{secondPayment}',org_id,id,'hubtel','momo','mtn','0241234567',689000,'confirmed',now() FROM online_order WHERE id='{secondOrder}';
            INSERT INTO order_refund (id,org_id,order_payment_id,amount,reason,status)
            SELECT '{first}',org_id,id,689000,'cancelled','refund_due' FROM order_payment WHERE id='{firstPayment}';
            INSERT INTO order_refund (id,org_id,order_payment_id,amount,reason,status)
            SELECT '{second}',org_id,id,689000,'cancelled','refund_due' FROM order_payment WHERE id='{secondPayment}'
            """
        );
        await using var box = await Box.StartAsync(db);
        using var owner = new Browser(box.Address);
        await owner.PostAsync("/sign-in", new { email = "ama@makola.test", password = "makola-owner" });
        await owner.PostAsync($"/manage/payments/{first}/record", new { reference = "HUB-987654" });
        await owner.PostAsync($"/manage/payments/{second}/record", new { reference = "HUB-987654" });
        Assert.Equal(
            "processed|HUB-987654",
            await db.OneAsync($"SELECT status||'|'||provider_reference FROM order_refund WHERE id='{first}'")
        );
        Assert.Equal("refund_due", await db.OneAsync($"SELECT status FROM order_refund WHERE id='{second}'"));
        Assert.Equal("1", await db.OneAsync("SELECT count(*) FROM audit_log WHERE command='order.refund.record'"));
    }
}
