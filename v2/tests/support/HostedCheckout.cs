using System.Net;

namespace Shopper.Tests.Support;

internal static class HostedCheckout
{
    public static void Initialize(FakePaystack provider) =>
        provider.Answers["/transaction/initialize"] = () =>
        {
            var id = (string)provider.Asked.Last(a => a.Path == "/transaction/initialize").Body!["reference"]!;
            return (
                200,
                $$$"""{"status":true,"data":{"reference":"{{{id}}}","authorization_url":"https://checkout.paystack.com/test"}}"""
            );
        };

    public static void Verify(FakePaystack provider, string id, long amount) =>
        provider.Answers[$"/transaction/verify/{id}"] = () => (200, $$$"""{"status":true,"data":{{{Success(id, amount)}}}}""");

    public static async Task NotifyAsync(Box box, string id, long amount)
    {
        var sent = FakePaystack.Event("charge.success", Success(id, amount));
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/webhooks/paystack")
        {
            Content = new ByteArrayContent(sent.Body),
        };
        request.Headers.Add(sent.Header, sent.Value);
        Assert.Equal(HttpStatusCode.OK, (await box.Http.SendAsync(request)).StatusCode);
    }

    private static string Success(string id, long amount) =>
        $$"""{"status":"success","reference":"{{id}}","id":491,"amount":{{amount}},"currency":"GHS"}""";
}
