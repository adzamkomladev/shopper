using System.Net;
using System.Net.Http.Json;
using Shopper.Contracts;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

/// <summary>Mobile money through the running box: a till asks, Paystack's signed event settles it, the till hears.</summary>
public sealed class MomoBoxTests
{
    [Fact]
    public async Task A_signed_event_settles_the_payment_and_the_till_hears_of_it()
    {
        using var paystack = new FakePaystack();
        paystack.Say("/charge", "pay_offline");
        await using var database = await Database.EmptyAsync();
        var (shop, register) = await DemoRegister.CreateAsync(database);
        var efua = (await register.SignInAsync(shop, database, "Efua Mensah", "1234")).Token;
        await using var box = await Box.StartAsync(database, paystack.Address);
        var (hub, heard) = await box.ListenAsync(register);
        await using var _ = hub;

        var request = new MomoRequest(125_000, "0241234567", "mtn", Guid.CreateVersion7());
        Assert.Equal(
            HttpStatusCode.Unauthorized,
            (await box.SendAsync(HttpMethod.Post, "/api/payments/momo", request, register)).StatusCode
        );
        var made = await box.SendAsync(HttpMethod.Post, "/api/payments/momo", request, register, efua);
        Assert.True(made.StatusCode == HttpStatusCode.Created, await made.Content.ReadAsStringAsync());
        await Until.TrueAsync(() => Task.FromResult(paystack.Asked.Count == 1), () => box.Log);

        var missing = $$"""{"reference":"{{request.Reference}}","status":"success","amount":1250}""";
        Assert.Equal(HttpStatusCode.BadRequest, await SendEventAsync(FakePaystack.Event("charge.success", missing)));
        var data = $$"""{"reference":"{{request.Reference}}","status":"success","amount":1250,"currency":"GHS"}""";
        Assert.Equal(
            HttpStatusCode.Unauthorized,
            await SendEventAsync(FakePaystack.Event("charge.success", data) with { Value = "t=1,v1=x" })
        );
        Assert.Equal(HttpStatusCode.OK, await SendEventAsync(FakePaystack.Event("charge.success", data)));
        var elsewhere = FakePaystack.Event("charge.success", """{"reference":"another system's"}""", older: true);
        Assert.Equal(HttpStatusCode.OK, await SendEventAsync(elsewhere));

        var mine = await box.SendAsync(HttpMethod.Get, "/api/payments/momo", null, register, efua);
        var unused = await mine.Content.ReadFromJsonAsync(ContractsJson.Default.MomoList);
        Assert.Equal(
            (request.Reference.ToString(), "confirmed", "******4567"),
            (unused!.Payments[0].Reference, unused.Payments[0].Status, unused.Payments[0].Phone)
        );
        await Until.TrueAsync(() => Task.FromResult(heard.Exists(s => s.Topic == "payments")));
        // The workflow that was waiting hears it too, and stops asking.
        await Until.TrueAsync(
            async () => await database.OneAsync("SELECT count(*) FROM runwick.wf_runs WHERE completed_at IS NOT NULL") == "1",
            () => box.Log
        );

        async Task<HttpStatusCode> SendEventAsync((byte[] Body, string Header, string Value) sent)
        {
            using var message = new HttpRequestMessage(HttpMethod.Post, "/api/webhooks/paystack")
            {
                Content = new ByteArrayContent(sent.Body),
            };
            message.Headers.Add(sent.Header, sent.Value);
            return (await box.Http.SendAsync(message)).StatusCode;
        }
    }

    [Fact]
    public async Task A_till_payment_through_Paystack_settles_to_the_shops_own_payout_account()
    {
        using var paystack = new FakePaystack();
        paystack.Say("/charge", "pay_offline");
        await using var database = await Database.EmptyAsync();
        var (shop, register) = await DemoRegister.CreateAsync(database);
        await database.RunAsync(
            "INSERT INTO kyb_case (org_id,business_name,subaccount_code) SELECT id,name,'ACCT_TILL' FROM org"
        );
        var efua = (await register.SignInAsync(shop, database, "Efua Mensah", "1234")).Token;
        await using var box = await Box.StartAsync(database, paystack.Address);

        var request = new MomoRequest(125_000, "0241234567", "mtn", Guid.CreateVersion7());
        await box.SendAsync(HttpMethod.Post, "/api/payments/momo", request, register, efua);
        await Until.TrueAsync(() => Task.FromResult(paystack.Asked.Count == 1), () => box.Log);

        var charge = Assert.Single(paystack.Asked, a => a.Path == "/charge").Body!;
        Assert.Equal("ACCT_TILL", (string?)charge["subaccount"]);
        Assert.Equal(request.Reference.ToString(), (string?)charge["reference"]);
    }
}
