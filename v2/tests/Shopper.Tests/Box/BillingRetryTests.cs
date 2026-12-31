using Shopper.Tests.Support;

namespace Shopper.Tests.BoxProcess;

public sealed class BillingRetryTests
{
    [Fact]
    public async Task Four_checkout_outages_then_success_keep_one_invoice_and_the_same_reference()
    {
        await using var database = await Database.EmptyAsync();
        var (_, register) = await DemoRegister.CreateAsync(database);
        using var provider = new FakePaystack();
        using var mail = new FakePaystack();
        var attempts = 0;
        provider.Answers["/transaction/initialize"] = () =>
        {
            var id = (string)provider.Asked.Last(call => call.Path == "/transaction/initialize").Body!["reference"]!;
            return Interlocked.Increment(ref attempts) < 5
                ? (503, """{"status":false,"message":"try again"}""")
                : (
                    200,
                    $$$"""{"status":true,"data":{"reference":"{{{id}}}","authorization_url":"https://checkout.paystack.com/test"}}"""
                );
        };
        await using var box = await Box.StartAsync(database, provider.Address);
        await SignupTests.EnableAsync(box, mail);
        await database.RunAsync(
            $"INSERT INTO subscription(org_id,billing_day,next_invoice_on) VALUES ('{register.Scope.OrgId}',least(28,extract(day from current_date)::int),current_date)"
        );
        await box.KillAsync();
        await box.StartAsync();
        await Until.TrueAsync(
            async () => await database.OneAsync("SELECT count(*) FROM invoice WHERE checkout_url IS NOT NULL") == "1",
            () => box.Log,
            90
        );
        var requests = provider.Asked.Where(call => call.Path == "/transaction/initialize").ToArray();
        Assert.Equal(5, requests.Length);
        Assert.Single(requests.Select(call => (string)call.Body!["reference"]!).Distinct());
        Assert.Equal(await database.OneAsync("SELECT reference FROM invoice"), (string)requests[0].Body!["reference"]!);
        Assert.Equal("1", await database.OneAsync("SELECT count(*) FROM invoice"));
    }
}
