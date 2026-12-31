using Shopper.Domain.Refunds;
using Shopper.Domain.Sales;
using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

public sealed class InterruptedPaymentTests
{
    [Theory]
    [InlineData("/charge")]
    [InlineData("/refund")]
    public async Task Restart_after_the_provider_received_the_request_never_sends_it_again(string path)
    {
        using var provider = new FakePaystack();
        provider.Say("/charge", "success");
        provider.Say("/transaction/verify/", "success");
        await using var database = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database, provider.Address);
        await using var till = await TestTill.EnrolAsync(box, database, shop);
        var cashier = await till.ReadyAsync();
        using var release = new ManualResetEventSlim();
        provider.Answers[path] = () =>
        {
            release.Wait(TimeSpan.FromSeconds(30));
            return null;
        };
        var basket = await till.Counter.ScanAsync(cashier, WebCounter.Milo);
        await till.Counter.AskMomoAsync(cashier, basket, 689_000, "0241234567", "mtn");
        if (path == "/refund")
        {
            await Until.TrueAsync(async () => await database.OneAsync("SELECT status FROM payment") == "confirmed");
            await till.Till.SyncOnceAsync();
            var paid = await till.Counter.ReadAsync(cashier);
            var receipt = (await till.Counter.PayAsync(cashier, paid, null)).Receipt!;
            await till.Till.SyncOnceAsync();
            var found = await till.Till.Returns.OpenAsync(receipt.SaleId);
            var all = new ReturnedLine(found.Sold.Sale.Lines.Single().Id, 1000);
            await till.Till.Returns.RefundAsync(cashier, found, new(Guid.CreateVersion7(), [all], TenderKinds.Momo, "Dented"));
        }
        await Until.TrueAsync(() => Task.FromResult(provider.Asked.Any(a => a.Path == path)));
        await box.KillAsync();
        release.Set();
        var reference = await database.OneAsync("SELECT reference FROM payment");
        provider.Say(path, path == "/charge" ? "success" : "processed");
        await box.StartAsync();

        if (path == "/charge")
        {
            await Until.TrueAsync(
                async () => await database.OneAsync("SELECT status FROM payment") == "confirmed",
                () => box.Log,
                80
            );
            Assert.Single(provider.Asked, a => a.Path == path);
            Assert.Contains(provider.Asked, a => a.Path == $"/transaction/verify/{reference}");
            await DeliverTwiceAsync(
                "charge.success",
                $$"""{"reference":"{{reference}}","status":"success","amount":6890,"currency":"GHS"}"""
            );
        }
        else
        {
            await Until.TrueAsync(
                async () => await database.OneAsync("SELECT count(*) FROM workflow_step WHERE name = 'refund'") == "1",
                () => box.Log,
                80
            );
            Assert.Equal("pending", await database.OneAsync("SELECT status FROM payment_refund"));
            await DeliverTwiceAsync(
                "refund.processed",
                $$"""{"transaction_reference":"{{reference}}","refund_reference":"R1","status":"processed","amount":6890}"""
            );
            Assert.Equal("processed", await database.OneAsync("SELECT status FROM payment_refund"));
        }
        Assert.Single(provider.Asked, a => a.Path == path);
        Assert.Equal("1", await database.OneAsync("SELECT count(*) FROM payment_event"));
        Assert.Equal("confirmed", await database.OneAsync("SELECT status FROM payment"));

        async Task DeliverTwiceAsync(string kind, string data)
        {
            var sent = FakePaystack.Event(kind, data);
            for (var copy = 0; copy < 2; copy++)
            {
                using var message = new HttpRequestMessage(HttpMethod.Post, "/api/webhooks/paystack")
                {
                    Content = new ByteArrayContent(sent.Body),
                };
                message.Headers.Add(sent.Header, sent.Value);
                using var answer = await box.Http.SendAsync(message);
                answer.EnsureSuccessStatusCode();
            }
        }
    }
}
