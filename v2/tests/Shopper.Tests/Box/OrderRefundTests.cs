using System.Net;
using Shopper.Application.Orders;
using Shopper.Application.Payments;
using Shopper.Persistence.Commands;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

/// <summary>T10. A refund is sent once, followed until the provider settles it, and explained when a person must look.</summary>
public sealed class OrderRefundTests : IAsyncLifetime
{
    private const string Private = "Insufficient balance for merchant 0241234567";
    private const string Accepted = """{"status":true,"data":{"status":"pending","id":43}}""";
    private readonly Guid _refund = Guid.CreateVersion7();
    private readonly Guid _payment = Guid.CreateVersion7();
    private readonly FakePaystack _provider = new();
    private Database _db = null!;
    private Guid _org;

    private int Sent => _provider.Asked.Count(a => a.Path == "/refund");
    private int Verified => _provider.Asked.Count(a => a.Path == "/refund/43");

    public async ValueTask InitializeAsync()
    {
        _db = await Database.EmptyAsync();
        var shop = await OnlineShop.OpenAsync(_db);
        _org = shop.Context.OrgId;
        var order = await shop.PlaceAsync(await shop.BasketAsync(("MILO-400", 1000)));
        await _db.RunAsync(
            $"""
            INSERT INTO order_payment (org_id,id,order_id,provider,provider_reference,method,phone,amount,status,confirmed_at)
            VALUES ('{_org}','{_payment}','{order}','paystack','{_payment}','card','0241234567',689000,'confirmed',now());
            INSERT INTO order_refund (org_id,id,order_payment_id,amount,reason)
            VALUES ('{_org}','{_refund}','{_payment}',689000,'late_payment')
            """
        );
    }

    [Fact]
    public async Task A_box_killed_while_sending_never_sends_again_and_a_signed_event_still_settles_it()
    {
        await using var box = await Box.StartAsync(_db, _provider.Address);
        _provider.Answers["/refund"] = () =>
        {
            box.KillAsync().GetAwaiter().GetResult();
            return null;
        };
        using (var producer = new JobProducer(_db))
            await producer.Commands.RunAsync("test", new CommandContext(_org, "test"), Stage);
        await Until.TrueAsync(() => Task.FromResult(box.Process.HasExited), () => box.Log);
        Assert.Equal("requested|", await StateAsync());
        await box.StartAsync();
        await Until.TrueAsync(async () => (await StateAsync()).Contains("did not complete"), () => box.Log, 90);
        Assert.StartsWith("requested|", await StateAsync());
        Assert.Equal(1, Sent);
        var sent = FakePaystack.Event(
            "refund.processed",
            $$"""{"transaction_reference":"{{_payment}}","amount":6890,"currency":"GHS","id":43}"""
        );
        using var notice = new HttpRequestMessage(HttpMethod.Post, "/api/webhooks/paystack")
        {
            Content = new ByteArrayContent(sent.Body),
        };
        notice.Headers.Add(sent.Header, sent.Value);
        Assert.Equal(HttpStatusCode.OK, (await box.Http.SendAsync(notice)).StatusCode);
        Assert.Equal("processed|", await StateAsync());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_lost_reply_or_a_claim_left_behind_asks_a_person_and_never_sends_again(bool claimed)
    {
        if (claimed)
            await _db.RunAsync("UPDATE order_refund SET status='requested'");
        _provider.Answers["/refund"] = () => (502, "bad gateway");
        await using var worker = await StartAsync(0.1);
        await Until.TrueAsync(async () => (await StateAsync()).Contains("did not complete"));
        await worker.StageAsync(new OrderRefundDue(_org, _refund));
        await Task.Delay(1_500);
        Assert.StartsWith("requested|", await StateAsync());
        Assert.Equal(claimed ? 0 : 1, Sent);
    }

    [Fact]
    public async Task A_busy_provider_is_asked_again_later_and_the_accepted_refund_is_followed_to_the_end()
    {
        _provider.Answers["/refund"] = () => Sent < 3 ? (429, Refusal) : (200, Accepted);
        _provider.Answers["/refund/43"] = () =>
            Verified switch
            {
                1 => (500, "down"),
                2 => (200, Accepted),
                _ => (200, """{"status":true,"data":{"status":"processed","id":43}}"""),
            };
        await using var worker = await StartAsync(0.1, 0.1, 0.1);
        await Until.TrueAsync(async () => (await StateAsync()).Contains("has not confirmed"), seconds: 15);
        await Until.TrueAsync(async () => await StateAsync() == "processed|", seconds: 15);
        Assert.Equal((3, 3), (Sent, Verified));
        await AssertPrivateAsync();
    }

    [Fact]
    public async Task A_provider_that_stays_busy_ends_the_tries_and_a_late_event_still_wins()
    {
        _provider.Answers["/refund"] = () => (429, Refusal);
        await using var worker = await StartAsync(0.1, 0.1);
        await Until.TrueAsync(async () => (await StateAsync()).StartsWith("failed|Paystack was too busy"), seconds: 15);
        Assert.Equal(3, Sent);
        await ApplyAsync(worker, "refund.processed");
        Assert.Equal("processed|", await StateAsync());
    }

    [Fact]
    public async Task A_refund_settled_while_waiting_to_try_again_is_not_sent_again()
    {
        _provider.Answers["/refund"] = () => (429, Refusal);
        await using var worker = await StartAsync(2);
        await Until.TrueAsync(async () => (await StateAsync()).StartsWith("pending|Paystack is busy"));
        await ApplyAsync(worker, "refund.processed");
        await Task.Delay(4_000);
        Assert.Equal("processed|", await StateAsync());
        Assert.Equal(1, Sent);
    }

    [Fact]
    public async Task A_refused_refund_says_why_without_the_providers_words()
    {
        _provider.Answers["/refund"] = () => (400, Refusal);
        await using var worker = await StartAsync(0.1);
        await Until.TrueAsync(async () => (await StateAsync()).StartsWith("failed|Paystack refused this refund"));
        await Task.Delay(1_500);
        Assert.Equal(1, Sent);
        await AssertPrivateAsync();
    }

    [Fact]
    public async Task A_refund_the_provider_could_not_finish_is_failed_with_a_reason()
    {
        _provider.Answers["/refund"] = () => (200, Accepted);
        _provider.Answers["/refund/43"] = () => (200, """{"status":true,"data":{"status":"failed","id":43}}""");
        await using var worker = await StartAsync();
        await Until.TrueAsync(async () => (await StateAsync()).StartsWith("failed|Paystack could not"), seconds: 15);
        Assert.Equal((1, 1), (Sent, Verified));

        // A new refund made from the provider dashboard replaces the failed one only on matching success.
        using var paystack = new Paystack(_provider.Settings);
        var refunds = new OrderRefunds(worker.Commands, _db.Source, paystack);
        var replacement = new ProviderEvent("refund.processed", _payment.ToString(), 689_000, RefundId: "44", Currency: "GHS");
        Assert.False(await refunds.ApplyAsync(replacement with { Amount = 12300 }, "test", default));
        Assert.False(await refunds.ApplyAsync(replacement with { Kind = "refund.failed" }, "test", default));
        Assert.True(await refunds.ApplyAsync(replacement, "test", default));
        Assert.Equal("processed|", await StateAsync());
        Assert.Equal("44", await _db.OneAsync("SELECT provider_reference FROM order_refund"));
    }

    private static string Refusal => $$"""{"status":false,"message":"{{Private}}"}""";

    private Task<Outcome<bool>> Stage(CommandScope scope)
    {
        scope.Stage(new OrderRefundDue(_org, _refund));
        return Task.FromResult(new Outcome<bool>(true, null));
    }

    private async Task<MomoWorker> StartAsync(params double[] checks)
    {
        var worker = await MomoWorker.StartAsync(_db, _provider, checks);
        await worker.StageAsync(new OrderRefundDue(_org, _refund));
        return worker;
    }

    private async Task ApplyAsync(MomoWorker worker, string kind)
    {
        using var paystack = new Paystack(_provider.Settings);
        var sent = new ProviderEvent(kind, _payment.ToString(), 689_000, RefundId: "43", Currency: "GHS");
        Assert.True(await new OrderRefunds(worker.Commands, _db.Source, paystack).ApplyAsync(sent, "test", default));
    }

    private Task<string> StateAsync() => _db.OneAsync("SELECT status||'|'||coalesce(failure_reason,'') FROM order_refund");

    private async Task AssertPrivateAsync() =>
        Assert.DoesNotContain(
            "Insufficient",
            await StateAsync() + await _db.OneAsync("SELECT string_agg(payload::text,'') FROM audit_log")
        );

    public async ValueTask DisposeAsync()
    {
        _provider.Dispose();
        await _db.DisposeAsync();
    }
}
