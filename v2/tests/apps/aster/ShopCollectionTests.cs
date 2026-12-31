using Shopper.Application.Orders;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

public sealed class ShopCollectionTests
{
    [Fact]
    public async Task One_wallet_prompt_pays_only_the_order_that_requested_the_code()
    {
        await using var db = await Database.EmptyAsync();
        var shop = await OnlineShop.OpenAsync(db);
        var basket = await shop.BasketAsync(("MILO-400", 1000));
        var order = await shop.PlaceAsync(basket);
        await db.RunAsync("INSERT INTO kyb_case (org_id,business_name,subaccount_code) SELECT id,name,'ACCT_TEST' FROM org");
        using var provider = new FakePaystack();
        provider.Say("/charge", "send_otp");
        provider.Say("/charge/submit_otp", "success");
        await using var box = await Box.StartAsync(db, provider.Address);
        await SignupTests.EnableAsync(box, provider);
        await using var aster = await box.StartSiblingAsync("aster");
        using var guest = new Browser(aster.Address);
        var root = $"/shop/makola/orders/{order}";
        var form = new
        {
            key = basket.Key,
            method = "momo",
            network = "telecel",
        };
        await guest.PostAsync($"{root}/pay", form);
        await guest.PostAsync($"{root}/pay", form);
        await Until.TrueAsync(
            async () => await db.OneAsync("SELECT count(*) FROM order_payment WHERE status='otp'") == "1",
            () => box.Log,
            10
        );
        var prompt = Assert.Single(provider.Asked, a => a.Path == "/charge").Body!;
        Assert.Equal("ACCT_TEST", (string?)prompt["subaccount"]);
        Assert.Equal("vod", (string?)prompt["mobile_money"]!["provider"]);
        Assert.Equal(6890L, (long)prompt["amount"]!);
        var id = (string)prompt["reference"]!;
        var code = new
        {
            key = basket.Key,
            payment = id,
            code = "501238",
        };
        await guest.PostAsync(
            $"{root}/pay/code",
            new
            {
                key = Guid.NewGuid(),
                payment = id,
                code = code.code,
            }
        );
        Assert.DoesNotContain(provider.Asked, a => a.Path == "/charge/submit_otp");
        await guest.PostAsync($"{root}/pay/code", code);
        await guest.PostAsync($"{root}/pay/code", code);
        await HostedCheckout.NotifyAsync(box, id, 6890);
        Assert.Single(provider.Asked, a => a.Path == "/charge/submit_otp");
        Assert.Equal("paid", await db.OneAsync("SELECT status FROM online_order"));
        Assert.Equal("1", await db.OneAsync("SELECT count(*) FROM journal_entry WHERE source='order'"));
        Assert.DoesNotContain(code.code, await db.OneAsync("SELECT string_agg(payload::text,'') FROM audit_log"));
    }

    [Fact]
    public async Task The_worker_verifies_a_missing_callback_at_the_deadline_and_returns_a_late_charge()
    {
        await using var db = await Database.EmptyAsync();
        var shop = await OnlineShop.OpenAsync(db);
        var id = await shop.PlaceAsync(await shop.BasketAsync(("MILO-400", 1000)));
        var payment = Guid.CreateVersion7();
        await db.RunAsync(
            $"""
            UPDATE online_order SET hold_expires_at=now()+interval '3 seconds' WHERE id='{id}';
            INSERT INTO order_payment (org_id,id,order_id,provider,provider_reference,method,phone,amount)
            VALUES ('{shop.Context.OrgId}','{payment}','{id}','paystack','{payment}','card','0241234567',689000)
            """
        );
        using var provider = new FakePaystack();
        HostedCheckout.Verify(provider, payment.ToString(), 6890);
        provider.Answers["/refund"] = () => (200, """{"status":true,"data":{"status":"pending","id":43}}""");
        await using var worker = await MomoWorker.StartAsync(db, provider);
        await worker.Get<OrderPaymentFlow>().StartAsync(shop.Context, payment, default);
        await Until.TrueAsync(
            async () => await db.OneAsync("SELECT count(*) FROM order_refund WHERE provider_reference='43'") == "1",
            seconds: 13
        );
        Assert.Single(provider.Asked, a => a.Path == $"/transaction/verify/{payment}");
        Assert.Single(provider.Asked, a => a.Path == "/refund");
        Assert.Equal("confirmed", await db.OneAsync("SELECT status FROM order_payment"));
        Assert.Equal("0", await db.OneAsync("SELECT count(*) FROM journal_entry"));
    }
}
