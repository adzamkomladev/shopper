using Shopper.Application.Billing;
using Shopper.Application.Orders;
using Shopper.Domain;
using Shopper.Persistence.Commands;
using Shopper.Tests.Support;

namespace Shopper.Tests.Server;

/// <summary>First durable steps in billing, maintenance, order collections and guest reviews.</summary>
public sealed class CommerceFlowTests
{
    [Fact]
    public async Task One_invoice_per_month_counts_each_live_register_at_its_store_and_keeps_its_snapshot()
    {
        await using var db = await Database.EmptyAsync();
        var orders = await OnlineOrders.OpenAsync(db);
        var org = orders.Context.OrgId;
        await db.RunAsync(
            $"""
            INSERT INTO subscription(org_id,billing_day,next_invoice_on) VALUES ('{org}',1,'2026-09-01');
            INSERT INTO store(org_id,name) VALUES ('{org}','Another shop');
            WITH extra AS (
              INSERT INTO device(org_id,branch_id,name) SELECT org_id,id,'Till '||n FROM branch,generate_series(2,5) n RETURNING *
            )
            INSERT INTO device_credential(org_id,device_id,token_hash,revoked_at)
              SELECT org_id,id,id::text,CASE WHEN name='Till 5' THEN now() END FROM extra
            """
        );
        using var provider = new FakePaystack();
        var period = new DateOnly(2026, 9, 1);
        await using (var worker = await MomoWorker.StartAsync(db, provider))
        {
            var flow = worker.Get<BillingFlow>();
            await flow.ScheduleAsync(orders.Context, period, default);
            await Until.TrueAsync(async () => await db.OneAsync("SELECT count(*) FROM invoice") == "1");
        }
        await db.RunAsync("UPDATE device_credential SET revoked_at=now()");
        await using var next = await MomoWorker.StartAsync(db, provider);
        await next.Get<BillingFlow>().ScheduleAsync(orders.Context, period, default);
        Assert.Equal(
            "2|4|3900000|23400000|open",
            await db.OneAsync("SELECT concat_ws('|',stores,terminals,vat,amount,status) FROM invoice")
        );
        Assert.Equal("2026-10-01", await db.OneAsync("SELECT next_invoice_on::text FROM subscription"));
        Assert.Equal("1", await orders.AuditsAsync("billing.invoice.issued"));
        Assert.Equal("0", await db.OneAsync("SELECT count(*) FROM invoice WHERE checkout_url IS NOT NULL"));
        // The schedule already points to October. The payment still belongs to September.
        var invoice = Guid.Parse(await db.OneAsync("SELECT id FROM invoice"));
        await db.RunAsync("UPDATE invoice SET status='paid',paid_at=now()");
        Assert.True(await next.Get<BillingFlow>().WakeAsync(orders.Context, invoice, default));
        await Until.TrueAsync(async () =>
            await db.OneAsync("SELECT status FROM workflow_run WHERE type='billing'") == "completed"
        );
        Assert.False(await next.Get<BillingFlow>().WakeAsync(orders.Context, invoice, default));
        Assert.Equal("1", await orders.AuditsAsync("billing.settled"));
    }

    [Fact]
    public async Task Maintenance_waits_for_the_original_entitlement_and_never_issues_an_unpaid_renewal()
    {
        await using var db = await Database.EmptyAsync();
        var orders = await OnlineOrders.OpenAsync(db);
        var licence = Guid.CreateVersion7();
        var until = DateTime.UtcNow.Date.AddDays(28);
        await db.RunAsync(
            $$"""
            INSERT INTO licence_purchase(org_id,reference,amount,terminals,maintenance_months,checkout_url,licence_id,status,paid_at,licence)
            VALUES ('{{orders.Context.OrgId}}','original',312000000,5,12,'paid','{{licence}}','paid',now(),
              '{"maintenanceUntil":"{{until:yyyy-MM-dd}}"}')
            """
        );
        using var provider = new FakePaystack();
        await using var worker = await MomoWorker.StartAsync(db, provider);
        var flow = worker.Get<RenewalFlow>();
        await flow.StartAsync(orders.Context, licence, default);
        await flow.StartAsync(orders.Context, licence, default);
        await Until.TrueAsync(async () => await orders.AuditsAsync("billing.renewal.due") == "1");
        Assert.Equal(
            $"renewal-{licence}-{until:yyyy-MM-dd}",
            await db.OneAsync("SELECT instance_id FROM workflow_run WHERE type='renewal'")
        );
        Assert.Equal("1", await db.OneAsync("SELECT count(*) FROM licence_purchase"));
        Assert.Equal("1", await db.OneAsync("SELECT count(*) FROM workflow_step WHERE name='remind-30'"));
        await Assert.ThrowsAsync<RuleException>(() =>
            flow.StartAsync(new CommandContext(Guid.CreateVersion7(), "test"), licence, default)
        );
    }

    [Fact]
    public async Task A_paid_renewal_ends_the_run_of_the_term_it_was_bought_for()
    {
        await using var db = await Database.EmptyAsync();
        var orders = await OnlineOrders.OpenAsync(db);
        var (licence, renewal) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        var until = DateTime.UtcNow.Date.AddDays(28);
        await db.RunAsync(
            $$"""
            INSERT INTO licence_purchase(org_id,reference,amount,terminals,maintenance_months,checkout_url,licence_id,status,paid_at,licence)
            VALUES ('{{orders.Context.OrgId}}','original',312000000,5,12,'paid','{{licence}}','paid',now(),
              '{"maintenanceUntil":"{{until:yyyy-MM-dd}}"}')
            """
        );
        using var provider = new FakePaystack();
        await using var worker = await MomoWorker.StartAsync(db, provider);
        var flow = worker.Get<RenewalFlow>();
        await flow.StartAsync(orders.Context, licence, default);
        await Until.TrueAsync(async () => await orders.AuditsAsync("billing.renewal.due") == "1");
        // Settling the payment moves the licence to its next term in the same transaction.
        await db.RunAsync(
            $$"""
            INSERT INTO licence_purchase(id,org_id,kind,reference,amount,terminals,maintenance_months,checkout_url,status,paid_at,
              renews_licence_id,renews_until)
            VALUES ('{{renewal}}','{{orders.Context.OrgId}}','renewal','renewal',60000000,5,12,'paid','paid',now(),
              '{{licence}}','{{until:yyyy-MM-dd}}');
            UPDATE licence_purchase SET licence='{"maintenanceUntil":"{{until.AddMonths(
                12
            ):yyyy-MM-dd}}"}' WHERE licence_id='{{licence}}'
            """
        );
        Assert.False(await flow.WakeAsync(new CommandContext(Guid.CreateVersion7(), "test"), renewal, default));
        Assert.True(await flow.WakeAsync(orders.Context, renewal, default));
        await Until.TrueAsync(async () =>
            await db.OneAsync("SELECT status FROM workflow_run WHERE type='renewal'") == "completed"
        );
        Assert.Equal(
            $"renewal-{licence}-{until:yyyy-MM-dd}|paid",
            await db.OneAsync("SELECT concat_ws('|',instance_id,current_step) FROM workflow_run WHERE type='renewal'")
        );
        Assert.False(await flow.WakeAsync(orders.Context, renewal, default));
        Assert.Equal("1", await orders.AuditsAsync("billing.renewal.record"));
        Assert.Equal("1", await orders.AuditsAsync("billing.renewal.due"));
    }

    [Fact]
    public async Task An_order_payment_with_no_answer_needs_verification_and_a_later_event_ends_the_wait()
    {
        await using var db = await Database.EmptyAsync();
        var orders = await OnlineOrders.OpenAsync(db);
        var order = await orders.PlaceAsync(TimeSpan.FromMinutes(-1), (OnlineOrders.Water, 1000));
        var payment = Guid.CreateVersion7();
        await db.RunAsync(
            $"""
            INSERT INTO order_payment(id,org_id,order_id,provider,method,phone,amount)
            VALUES ('{payment}','{orders.Context.OrgId}','{order}','paystack','card','0241234567',50000)
            """
        );
        using var provider = new FakePaystack();
        await using var worker = await MomoWorker.StartAsync(db, provider);
        var flow = worker.Get<OrderPaymentFlow>();
        await flow.StartAsync(orders.Context, payment, default);
        await flow.StartAsync(orders.Context, payment, default);
        await Until.TrueAsync(async () => await orders.AuditsAsync("order.payment.verify") == "1");
        Assert.Equal("pending", await db.OneAsync("SELECT status FROM order_payment"));
        Assert.Equal("0", await db.OneAsync("SELECT count(*) FROM journal_entry"));
        Assert.False(await flow.WakeAsync(new CommandContext(Guid.CreateVersion7(), "test"), payment, default));
        await db.RunAsync("UPDATE order_payment SET status='failed'");
        Assert.True(await flow.WakeAsync(orders.Context, payment, default));
        await Until.TrueAsync(async () =>
            await db.OneAsync("SELECT status FROM workflow_run WHERE type='order-payment'") == "completed"
        );
        Assert.Equal("1", await orders.AuditsAsync("order.payment.verify"));
    }

    [Theory]
    [InlineData("The delivery was on time.", "published")]
    [InlineData("Visit shop.example.com", "flagged")]
    [InlineData("Call 024 123 4567", "flagged")]
    [InlineData("Scammers", "flagged")]
    public async Task A_review_is_screened_once_after_hand_over(string comment, string state)
    {
        await using var db = await Database.EmptyAsync();
        var orders = await OnlineOrders.OpenAsync(db);
        var order = await orders.PlaceAsync(TimeSpan.FromHours(1), (OnlineOrders.Water, 1000));
        using var provider = new FakePaystack();
        await using var worker = await MomoWorker.StartAsync(db, provider);
        var flow = worker.Get<OrderReviewFlow>();
        await Assert.ThrowsAsync<RuleException>(() => flow.StartAsync(orders.Context, order, default));
        await db.RunAsync(
            $"""
            UPDATE online_order SET status='completed',completed_at=now()-interval '3 days';
            INSERT INTO order_review(org_id,order_id,branch_id,author_name,rating,comment)
              SELECT org_id,id,branch_id,'Esi',4,'{comment}' FROM online_order
            """
        );
        await flow.StartAsync(orders.Context, order, default);
        await flow.StartAsync(orders.Context, order, default);
        await Until.TrueAsync(async () => await db.OneAsync("SELECT status FROM order_review") == state);
        Assert.Equal("1", await orders.AuditsAsync("review.screened"));
        Assert.Equal("0", await db.OneAsync("SELECT count(*) FROM audit_log WHERE payload::text LIKE '%024 123%'"));
        Assert.Equal(
            state == "flagged" ? "waiting" : "completed",
            await db.OneAsync("SELECT status FROM workflow_run WHERE type='order-review'")
        );
    }
}
