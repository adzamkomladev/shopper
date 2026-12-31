using System.Buffers.Text;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using NSec.Cryptography;
using Shopper.Domain;

namespace Shopper.Application.Billing;

public sealed partial class BoxLicence
{
    /// <summary>One operator-initiated check-in. Never follow a redirect with the signed machine credential.</summary>
    public async Task<string?> CheckInAsync(Uri server)
    {
        if (Load("licence.json") is not { } file || !Genuine(file))
            return "Install the licence for this machine before checking in.";
        const string path = "/licence/confirmations";
        var at = IsoTime.Format(DateTimeOffset.UtcNow);
        using var key = OpenKey();
        var signature = SignatureAlgorithm.Ed25519.Sign(key, LicenceIssuer.CheckMessage(path, at));
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(server, path));
        request.Content = new StringContent("{}", Encoding.UTF8, "application/json");
        request.Headers.Add("shopper-licence", Base64Url.EncodeToString(Encoding.UTF8.GetBytes(file.ToJsonString())));
        request.Headers.Add("shopper-signed-at", at);
        request.Headers.Add("shopper-path", path);
        request.Headers.Add("shopper-signature", Base64Url.EncodeToString(signature));
        using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
        {
            Timeout = TimeSpan.FromSeconds(20),
            MaxResponseContentBufferSize = 16384,
        };
        using var response = await client.SendAsync(request);
        if (response.StatusCode == HttpStatusCode.Gone)
            return "This licence has moved to another box. Contact support.";
        if (!response.IsSuccessStatusCode)
            return "Check-in failed. Check the server address and box clock, then try again.";
        var bytes = await response.Content.ReadAsByteArrayAsync();
        if (Parse(bytes) is not { } receipt || LastContact(file, receipt) <= LastContact(file, Load("confirmation.json")))
            return "The licence server did not supply a newer signed confirmation.";
        if (receipt.Remove("renewed", out var renewal))
        {
            if (
                renewal is not JsonObject next
                || (string?)next["org"] != (string?)file["org"]
                || !Accept(Encoding.UTF8.GetBytes(next.ToJsonString()), false)
            )
                return "The renewed licence did not match this installation. Check Billing.";
        }
        Save("confirmation.json", receipt, true);
        return null;
    }
}
