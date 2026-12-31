using Shopper.Application.Orders;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

/// <summary>A payment whose answer was lost is checked again, and never charged again.</summary>
public sealed class ShopRecoveryTests
{
    private const string Verified = "SELECT count(*) FROM workflow_step WHERE name LIKE 'verify%'";
    private const string Later =
        "SET session_replication_role=replica; UPDATE workflow_step SET created_at=created_at-interval '3 days'; RESET session_replication_role";

    [Theory]
    [InlineData("pending")]
    [InlineData("expired")]
    public async Task A_lost_answer_is_checked_again_on_a_timer_and_the_late_charge_goes_back_once(string status)
    {
        await using var db = await Database.EmptyAsync();
        var (shop, payment) = await UnansweredAsync(db, status);
        using var provider = new FakePaystack();
        provider.Answers["/transaction/verify/"] = () => null;
        provider.Answers["/refund"] = () => (200, """{"status":true,"data":{"status":"pending","id":43}}""");
        await using (var worker = await MomoWorker.StartAsync(db, provider))
        {
            await worker.Get<OrderPaymentFlow>().StartAsync(shop.Context, payment, default);
            await Until.TrueAsync(() => Task.FromResult(Checks(provider, payment) > 0));
        }
        HostedCheckout.Verify(provider, payment.ToString(), 6890);
        // The timer has to survive the restart.
        await using var restarted = await MomoWorker.StartAsync(db, provider);
        await Until.TrueAsync(
            async () => await db.OneAsync("SELECT count(*) FROM order_refund WHERE provider_reference='43'") == "1",
            seconds: 60
        );
        await Until.TrueAsync(async () => await StepAsync(db) == "confirmed|completed");
        Assert.Equal("2", await db.OneAsync(Verified));
        Assert.Equal("2", await db.OneAsync("SELECT count(*) FROM audit_log WHERE command='order.payment.verify'"));
        Assert.Single(provider.Asked, a => a.Path == "/refund");
        Assert.DoesNotContain(provider.Asked, a => a.Path == "/charge");
    }

    [Fact]
    public async Task Checks_stop_after_the_last_retry_and_a_later_success_still_settles()
    {
        await using var db = await Database.EmptyAsync();
        var (shop, payment) = await UnansweredAsync(db, "expired");
        // A workflow from the previous release stopped after this checkpoint.
        await db.RunAsync(
            $$"""
            INSERT INTO workflow_run (org_id,instance_id,type,business_key,status,current_step,engine)
            VALUES ('{{shop.Context.OrgId}}','{{payment}}','order-payment','{{payment}}','waiting','verify','runwick');
            INSERT INTO workflow_step (org_id,instance_id,name,output,created_at)
            VALUES ('{{shop.Context.OrgId}}','{{payment}}','verify','{}',now()-interval '3 days')
            """
        );
        using var provider = new FakePaystack();
        provider.Answers["/transaction/verify/"] = () => (200, """{"status":true,"data":{"status":"ongoing"}}""");
        await using var worker = await MomoWorker.StartAsync(db, provider);
        var flow = worker.Get<OrderPaymentFlow>();
        Assert.True(await flow.WakeAsync(shop.Context, payment, default));
        for (var done = 2; done <= OrderPaymentFlow.Retries.Count; done++)
        {
            await Until.TrueAsync(async () => await db.OneAsync(Verified) == $"{done}");
            await db.RunAsync(Later);
            Assert.True(await flow.WakeAsync(shop.Context, payment, default));
        }
        await Until.TrueAsync(async () => await StepAsync(db) == "unconfirmed|waiting");
        await flow.WakeAsync(shop.Context, payment, default);
        await Until.TrueAsync(() => Task.FromResult(Checks(provider, payment) == OrderPaymentFlow.Retries.Count - 1));
        Assert.Equal($"{OrderPaymentFlow.Retries.Count}", await db.OneAsync(Verified));
        Assert.Equal("1", await db.OneAsync("SELECT count(*) FROM audit_log WHERE command='order.payment.unconfirmed'"));
        HostedCheckout.Verify(provider, payment.ToString(), 6890);
        var order = Guid.Parse(await db.OneAsync("SELECT id FROM online_order"));
        await worker.StageAsync(new Shopper.Persistence.Commands.OrderCollection(shop.Context.OrgId, order, payment, true));
        await Until.TrueAsync(async () => await StepAsync(db) == "confirmed|completed");
        Assert.Equal("1", await db.OneAsync("SELECT count(*) FROM order_refund WHERE reason='late_payment'"));
    }

    [Fact]
    public async Task A_definite_failure_ends_the_checks_on_a_replaced_payment_and_leaves_it_expired()
    {
        await using var db = await Database.EmptyAsync();
        var (shop, payment) = await UnansweredAsync(db, "expired");
        using var provider = new FakePaystack();
        provider.Answers["/transaction/verify/"] = () =>
            (200, $$$"""{"status":true,"data":{"status":"failed","reference":"{{{payment}}}"}}""");
        await using var worker = await MomoWorker.StartAsync(db, provider);
        await worker.Get<OrderPaymentFlow>().StartAsync(shop.Context, payment, default);
        await Until.TrueAsync(async () => await StepAsync(db) == "expired|completed");
        Assert.Equal("expired", await db.OneAsync("SELECT status FROM order_payment"));
        Assert.Equal(1, Checks(provider, payment));
    }

    [Fact]
    public async Task A_refused_prompt_fails_at_once_and_the_same_wallet_can_try_again()
    {
        await using var db = await Database.EmptyAsync();
        var shop = await OnlineShop.OpenAsync(db);
        var basket = await shop.BasketAsync(("MILO-400", 1000));
        var url = $"/shop/makola/orders/{await shop.PlaceAsync(basket)}";
        using var provider = new FakePaystack();
        provider.Answers["/charge"] = () => (400, """{"status":false,"message":"Invalid phone number"}""");
        await using var box = await Box.StartAsync(db, provider.Address);
        await SignupTests.EnableAsync(box, provider);
        using var guest = new Browser(box.Address);
        var form = new
        {
            key = basket.Key,
            method = "momo",
            network = "mtn",
        };
        await guest.PostAsync($"{url}/pay", form);
        await Until.TrueAsync(async () => await db.OneAsync("SELECT status FROM order_payment") == "failed", () => box.Log);
        provider.Say("/charge", "send_otp");
        await guest.PostAsync($"{url}/pay", form);
        await Until.TrueAsync(
            async () => await db.OneAsync("SELECT count(*) FROM order_payment WHERE status='otp'") == "1",
            () => box.Log
        );
        // A refused code says nothing about the original charge.
        provider.Answers["/charge/submit_otp"] = () => (400, """{"status":false,"message":"Not allowed"}""");
        var payment = await db.OneAsync("SELECT id FROM order_payment WHERE status='otp'");
        await guest.PostAsync(
            $"{url}/pay/code",
            new
            {
                key = basket.Key,
                payment,
                code = "501238",
            }
        );
        Assert.Single(provider.Asked, a => a.Path == "/charge/submit_otp");
        Assert.Equal("pending", await db.OneAsync($"SELECT status FROM order_payment WHERE id='{payment}'"));
    }

    [Fact]
    public async Task A_card_setup_cut_short_can_be_repeated_only_after_the_provider_timeout()
    {
        await using var db = await Database.EmptyAsync();
        var shop = await OnlineShop.OpenAsync(db);
        var basket = await shop.BasketAsync(("MILO-400", 1000));
        var url = $"/shop/makola/orders/{await shop.PlaceAsync(basket)}";
        using var provider = new FakePaystack();
        using var killed = new ManualResetEventSlim();
        provider.Answers["/transaction/initialize"] = () =>
        {
            killed.Wait(TimeSpan.FromSeconds(20));
            return null;
        };
        await using var box = await Box.StartAsync(db, provider.Address);
        await SignupTests.EnableAsync(box, provider);
        using var guest = new Browser(box.Address);
        var cut = guest.PostAsync($"{url}/pay", new { key = basket.Key, method = "card" });
        await Until.TrueAsync(() => Task.FromResult(provider.Asked.Any(a => a.Path == "/transaction/initialize")), () => box.Log);
        await box.KillAsync();
        killed.Set();
        await Assert.ThrowsAnyAsync<HttpRequestException>(() => cut);
        HostedCheckout.Initialize(provider);
        await box.StartAsync();
        var first = await db.OneAsync("SELECT id FROM order_payment WHERE status='pending' AND checkout_url IS NULL");
        var again = new
        {
            key = basket.Key,
            method = "card",
            replace = first,
        };
        await db.RunAsync("UPDATE order_payment SET created_at=now()");
        await guest.PostAsync($"{url}/pay", again);
        Assert.Equal("1", await db.OneAsync("SELECT count(*) FROM order_payment"));
        await db.RunAsync("UPDATE order_payment SET created_at=now()-interval '1 minute'");
        Assert.DoesNotContain("checkout.paystack.com", await guest.PostAsync($"{url}/pay", again with { replace = null! }));
        Assert.Contains("checkout.paystack.com", await guest.PostAsync($"{url}/pay", again));
        Assert.Equal("expired", await db.OneAsync($"SELECT status FROM order_payment WHERE id='{first}'"));
        var second = await db.OneAsync("SELECT id FROM order_payment WHERE status='pending'");
        await db.RunAsync("UPDATE order_payment SET created_at=created_at-interval '1 minute'");
        await guest.PostAsync($"{url}/pay", again with { replace = second });
        Assert.Equal("2", await db.OneAsync("SELECT count(*) FROM order_payment"));
    }

    private static async Task<(OnlineShop Shop, Guid Payment)> UnansweredAsync(Database db, string status)
    {
        var shop = await OnlineShop.OpenAsync(db);
        var order = await shop.PlaceAsync(await shop.BasketAsync(("MILO-400", 1000)));
        var payment = Guid.CreateVersion7();
        await db.RunAsync(
            $"""
            UPDATE online_order SET hold_expires_at=now()+interval '2 seconds' WHERE id='{order}';
            INSERT INTO order_payment (org_id,id,order_id,provider,provider_reference,method,phone,amount,status)
            VALUES ('{shop.Context.OrgId}','{payment}','{order}','paystack','{payment}','card','0241234567',689000,'{status}')
            """
        );
        return (shop, payment);
    }

    private static int Checks(FakePaystack provider, Guid payment) =>
        provider.Asked.Count(a => a.Path == $"/transaction/verify/{payment}");

    private static Task<string> StepAsync(Database db) =>
        db.OneAsync("SELECT concat_ws('|',current_step,status) FROM workflow_run WHERE type='order-payment'");
}
