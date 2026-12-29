using Shopper.Application.Payments;
using Shopper.Contracts;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

/// <summary>Only Hubtel's authenticated status lookup may settle a payment. The answer to the prompt never does.</summary>
public sealed class HubtelReplyTests
{
    private const string Receive = "/merchantaccount/merchants/12345/receivemoney/mobilemoney";
    private const string Status = "/transactions/12345/status";

    [Theory]
    [InlineData(200, """{"ResponseCode":"0000"}""")]
    [InlineData(200, """{"ResponseCode":"0005"}""")]
    [InlineData(200, """{"ResponseCode":"2001"}""")]
    [InlineData(200, """{"ResponseCode":"9999"}""")]
    [InlineData(400, """{"ResponseCode":"0005"}""")]
    [InlineData(400, """{"ResponseCode":"0001"}""")]
    [InlineData(402, """{"ResponseCode":"4101"}""")]
    [InlineData(422, """{"Message":"Refused"}""")]
    public async Task An_unverified_answer_is_settled_only_by_a_matching_status_lookup(int http, string body)
    {
        using var provider = new FakePaystack();
        var reference = Guid.CreateVersion7().ToString();
        provider.Answers[Receive] = () => (http, body);

        // No usable lookup: still waiting, never a guess.
        provider.Answers[Status] = () => (503, "unavailable");
        Assert.Equal(MomoStatus.Pending, await ChargeAsync(provider, reference));
        Assert.Single(provider.Asked, a => a.Path == Status);

        Look(provider, "Unpaid", "12.50", reference);
        Assert.Equal(MomoStatus.Pending, await ChargeAsync(provider, reference));
        Look(provider, "Paid", "12.49", reference);
        Assert.Equal(MomoStatus.Pending, await ChargeAsync(provider, reference));
        Look(provider, "Failed", "12.50", Guid.CreateVersion7().ToString());
        Assert.Equal(MomoStatus.Pending, await ChargeAsync(provider, reference));
        Look(provider, "Paid", "12.50", reference, 400);
        Assert.Equal(MomoStatus.Pending, await ChargeAsync(provider, reference));
        Look(provider, "Failed", "12.50", reference);
        Assert.Equal(MomoStatus.Failed, await ChargeAsync(provider, reference));
        Look(provider, "Paid", "12.50", reference);
        Assert.Equal(MomoStatus.Confirmed, await ChargeAsync(provider, reference));
    }

    [Theory]
    [InlineData(500, """{"ResponseCode":"2001"}""")]
    [InlineData(502, "gateway timeout")]
    [InlineData(400, "not json")]
    [InlineData(200, "not json")]
    [InlineData(200, """{"ResponseCode":"nope"}""")]
    [InlineData(200, """{"ResponseCode":"0001"}""")]
    public async Task A_server_error_an_unreadable_answer_and_a_sent_prompt_wait_for_the_normal_checks(int http, string body)
    {
        using var provider = new FakePaystack();
        provider.Answers[Receive] = () => (http, body);

        Assert.Equal(MomoStatus.Pending, await ChargeAsync(provider, Guid.CreateVersion7().ToString()));
        Assert.DoesNotContain(provider.Asked, a => a.Path == Status);
    }

    [Fact]
    public async Task An_uncertain_till_prompt_stays_pending_and_a_scheduled_check_confirms_it_without_a_second_prompt()
    {
        await using var db = await Database.EmptyAsync();
        var (shop, register) = await DemoRegister.CreateAsync(db);
        var token = (await register.SignInAsync(shop, db, "Efua Mensah", "1234")).Token;
        using var provider = new FakePaystack();
        await using var box = await Box.StartAsync(db, provider.Address);
        await HubtelTests.ConfigureAsync(db, box, provider);
        provider.Answers[Receive] = () => (200, """{"ResponseCode":"0005"}""");
        var request = new MomoRequest(125_000, "0241234567", "mtn", Guid.CreateVersion7());

        await box.SendAsync(HttpMethod.Post, "/api/payments/momo", request, register, token);

        await Until.TrueAsync(
            async () => await db.OneAsync("SELECT count(*) FROM audit_log WHERE command='payment.momo.updated'") == "1",
            () => box.Log
        );
        Assert.Equal("pending", await db.OneAsync("SELECT status FROM payment"));
        Look(provider, "Paid", "12.50", request.Reference.ToString()!);
        await Until.TrueAsync(async () => await db.OneAsync("SELECT status FROM payment") == "confirmed", () => box.Log, 30);
        Assert.Single(provider.Asked, a => a.Path == Receive);
    }

    private static void Look(FakePaystack provider, string status, string amount, string reference, int http = 200) =>
        provider.Answers[Status] = () =>
            (
                http,
                $$$"""{"responseCode":"0000","data":{"status":"{{{status}}}","amount":{{{amount}}},"transactionId":"txn","clientReference":"{{{reference}}}"}}"""
            );

    private static async Task<string> ChargeAsync(FakePaystack provider, string reference)
    {
        var callback = new Uri("https://pay.example.test/api/webhooks/hubtel");
        using var hubtel = new Hubtel("merchant", FakePaystack.Secret, "12345", callback, provider.Address, provider.Address);
        var charge = new MomoCharge(reference, 125_000, "0241234567", "mtn", "payer@example.test");
        return (await hubtel.ChargeAsync(charge, TestContext.Current.CancellationToken)).Status;
    }
}
