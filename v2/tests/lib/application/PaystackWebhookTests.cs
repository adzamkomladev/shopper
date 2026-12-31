using System.Text;
using Shopper.Application.Payments;
using Shopper.Tests.Support;

namespace Shopper.Tests.Server;

public sealed class PaystackWebhookTests
{
    private static readonly PaystackSettings Settings = new(FakePaystack.Key, FakePaystack.Secret, PaystackSettings.Live);
    private const string Data = """{"reference":"r-1","status":"success","amount":1250,"currency":"GHS"}""";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_signed_event_is_read(bool older)
    {
        var (body, header, value) = FakePaystack.Event("charge.success", Data, older);
        Assert.Equal(new ProviderEvent("charge.success", "r-1", 125_000, Currency: "GHS"), Read(body, header, value));
    }

    [Fact]
    public void A_refund_event_keeps_both_names_the_provider_gives_it()
    {
        var data = """{"transaction_reference":"r-1","refund_reference":"R1","status":"processed","amount":"400"}""";
        var (body, header, value) = FakePaystack.Event("refund.processed", data);
        Assert.Equal(new ProviderEvent("refund.processed", "r-1", 40_000, RefundReference: "R1"), Read(body, header, value));
    }

    [Fact]
    public void A_changed_body_a_wrong_signature_or_an_old_one_proves_nothing()
    {
        var (body, header, value) = FakePaystack.Event("charge.success", Data);
        var changed = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(body).Replace("1250", "9250"));
        Assert.Null(Read(changed, header, value));
        Assert.Null(Read(body, header, null));
        Assert.Null(Read(body, header, "t=1,v1=nonsense"));
        Assert.Null(Read(body, PaystackWebhook.OlderHeader, new string('0', 128)));
        var (late, _, stale) = FakePaystack.Event("charge.success", Data, at: DateTimeOffset.UtcNow.AddMinutes(-6));
        Assert.Null(Read(late, header, stale));
        // With no key set, nothing can be genuine.
        Assert.Null(
            PaystackWebhook.Read(Settings with { Key = null, WebhookSecret = null }, body, value, value, DateTimeOffset.UtcNow)
        );
    }

    private static ProviderEvent? Read(byte[] body, string header, string? value) =>
        PaystackWebhook.Read(
            Settings,
            body,
            header == PaystackWebhook.Header ? value : null,
            header == PaystackWebhook.OlderHeader ? value : null,
            DateTimeOffset.UtcNow
        );
}
