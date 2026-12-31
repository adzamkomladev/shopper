using System.Net;
using System.Text;
using Shopper.Contracts;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

public sealed class HubtelTests
{
    private const string Receive = "/merchantaccount/merchants/12345/receivemoney/mobilemoney";
    private const string Status = "/transactions/12345/status?clientReference=";

    [Fact]
    public async Task A_lost_prompt_reply_survives_restart_and_a_provider_change_without_trusting_an_unsigned_callback()
    {
        await using var db = await Database.EmptyAsync();
        var (shop, register) = await DemoRegister.CreateAsync(db);
        var token = (await register.SignInAsync(shop, db, "Efua Mensah", "1234")).Token;
        using var provider = new FakePaystack();
        await using var box = await Box.StartAsync(db, provider.Address);
        await ConfigureAsync(db, box, provider);
        provider.Answers[Receive] = () => (502, "gateway timeout");
        var request = new MomoRequest(12_345_600, "0241234567", "mtn", Guid.CreateVersion7());
        var made = await box.SendAsync(HttpMethod.Post, "/api/payments/momo", request, register, token);
        Assert.True(made.StatusCode == HttpStatusCode.Created, await made.Content.ReadAsStringAsync());
        var id = request.Reference.ToString()!;
        await Until.TrueAsync(() => Task.FromResult(provider.Asked.Any(a => a.Path == Receive)), () => box.Log);
        var sent = Assert.Single(provider.Asked, a => a.Path == Receive).Body!;
        Assert.Equal("233241234567", (string?)sent["CustomerMsisdn"]);
        Assert.Equal("mtn-gh", (string?)sent["Channel"]);
        Assert.Equal("1234.56", sent["Amount"]!.ToJsonString());
        Assert.Equal(id, (string?)sent["ClientReference"]);
        Assert.Equal("https://pay.example.test/api/webhooks/hubtel", (string?)sent["PrimaryCallbackUrl"]);
        await box.KillAsync();
        await db.RunAsync("UPDATE org SET momo_provider='paystack'");
        await box.StartAsync();
        await box.SendAsync(HttpMethod.Post, "/api/payments/momo", request, register, token);
        await HostedCheckout.NotifyAsync(box, id, 123456);
        await NotifyAsync(box, provider, id, "1234.55");
        await NotifyAsync(box, provider, id, "1234.56", "Unpaid");
        await NotifyAsync(box, provider, id, "1234.56", returned: Guid.CreateVersion7().ToString());
        Assert.Equal("pending", await db.OneAsync("SELECT status FROM payment"));
        await NotifyAsync(box, provider, id, "1234.56");
        await NotifyAsync(box, provider, id, "1234.56");
        Assert.Equal(
            "confirmed:hubtel:txn",
            await db.OneAsync("SELECT concat_ws(':',status,provider,provider_reference) FROM payment")
        );
        Assert.Equal("1", await db.OneAsync("SELECT count(*) FROM payment_event WHERE provider='hubtel'"));
        Assert.Single(provider.Asked, a => a.Path == Receive);
        Assert.DoesNotContain(provider.Asked, a => a.Path == "/charge");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_shop_with_only_Hubtel_collects_once_or_owes_a_manual_refund_after_cancellation(bool cancel)
    {
        await using var db = await Database.EmptyAsync();
        var shop = await OnlineShop.OpenAsync(db);
        var basket = await shop.BasketAsync(("MILO-400", 1000));
        var order = await shop.PlaceAsync(basket);
        using var provider = new FakePaystack();
        await using var box = await Box.StartAsync(db);
        await ConfigureAsync(db, box, provider);
        await using var aster = await box.StartSiblingAsync("aster");
        using var guest = new Browser(aster.Address);
        var root = $"/shop/makola/orders/{order}";
        var form = new
        {
            key = basket.Key,
            method = "momo",
            network = "telecel",
        };
        var page = WebUtility.HtmlDecode(await guest.PostAsync($"{root}/pay", form));
        Assert.Contains("\"canPayByCard\":false", page);
        Assert.Contains("\"canPayByWallet\":true", page);
        await guest.PostAsync($"{root}/pay", form);
        await Until.TrueAsync(() => Task.FromResult(provider.Asked.Any(a => a.Path == Receive)), () => box.Log);
        var prompt = Assert.Single(provider.Asked, a => a.Path == Receive).Body!;
        Assert.Equal("vodafone-gh", (string?)prompt["Channel"]);
        Assert.Equal("68.90", prompt["Amount"]!.ToJsonString());
        var id = (string)prompt["ClientReference"]!;
        if (cancel)
            await guest.PostAsync($"{root}/cancel", new { key = basket.Key });
        await NotifyAsync(box, provider, id, "68.90");
        await NotifyAsync(box, provider, id, "68.90");
        Assert.Equal(cancel ? "cancelled" : "paid", await db.OneAsync("SELECT status FROM online_order"));
        Assert.Equal(cancel ? "0" : "1", await db.OneAsync("SELECT count(*) FROM journal_entry WHERE source='order'"));
        if (cancel)
            await Until.TrueAsync(
                async () => await db.OneAsync("SELECT count(*) FROM order_refund WHERE status='refund_due'") == "1",
                () => box.Log
            );
        else
            Assert.Equal("0", await db.OneAsync("SELECT count(*) FROM order_refund"));
        Assert.Equal("1", await db.OneAsync("SELECT count(*) FROM payment_event WHERE provider='hubtel'"));
        Assert.DoesNotContain(provider.Asked, a => a.Path == "/refund");
    }

    internal static async Task ConfigureAsync(Database db, Box box, FakePaystack provider)
    {
        await db.RunAsync("UPDATE org SET momo_provider='hubtel'");
        box.Settings["SHOPPER_HUBTEL_CLIENT_ID"] = "merchant";
        box.Settings["SHOPPER_HUBTEL_CLIENT_SECRET"] = FakePaystack.Secret;
        box.Settings["SHOPPER_HUBTEL_MERCHANT_ACCOUNT"] = "12345";
        box.Settings["SHOPPER_HUBTEL_CALLBACK_URL"] = "https://pay.example.test/api/webhooks/hubtel";
        box.Settings["SHOPPER_HUBTEL_ADDRESS"] = box.Settings["SHOPPER_HUBTEL_STATUS_ADDRESS"] = provider.Address.ToString();
        provider.Answers[Receive] = () => (200, """{"ResponseCode":"0001"}""");
        await SignupTests.EnableAsync(box, provider);
    }

    private static async Task NotifyAsync(
        Box box,
        FakePaystack provider,
        string id,
        string amount,
        string status = "Paid",
        string? returned = null
    )
    {
        provider.Answers[Status + id] = () =>
            (
                200,
                $$$"""
                {"responseCode":"0000","data":{"status":"{{{status}}}","amount":{{{amount}}},"transactionId":"txn","clientReference":"{{{returned
                    ?? id}}}"}}
                """
            );
        using var body = new StringContent(
            $$$"""{"ResponseCode":"0000","Data":{"ClientReference":"{{{id}}}","Amount":98.00}}""",
            Encoding.UTF8,
            "application/json"
        );
        using var response = await box.Http.PostAsync("/api/webhooks/hubtel", body);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }
}
