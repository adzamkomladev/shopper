using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Shopper.Sync;

namespace Shopper.Tests.Tills;

/// <summary>
/// A box signs its own certificate the way Caddy does: a root, an intermediate, and the server's own. The till pins the
/// root and is sent the other two.
/// </summary>
public sealed class ServerTrustTests
{
    [Fact]
    public async Task A_till_trusts_the_box_it_pinned_and_nobody_else()
    {
        var (pinned, box) = Authority("127.0.0.1");
        var (_, impostor) = Authority("127.0.0.1");
        var trust = new ServerTrust(pinned.ExportCertificatePem());

        Assert.Equal("hello", await ReadAsync(trust, box, "127.0.0.1"));
        await Assert.ThrowsAsync<HttpRequestException>(() => ReadAsync(trust, impostor, "127.0.0.1"));
        // Signed by the right box, for another name.
        await Assert.ThrowsAsync<HttpRequestException>(() => ReadAsync(trust, box, "localhost"));
        await Assert.ThrowsAsync<HttpRequestException>(() => ReadAsync(new ServerTrust(null), box, "127.0.0.1"));
    }

    private static async Task<string> ReadAsync(ServerTrust trust, SslStreamCertificateContext certificate, string host)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var serving = ServeAsync(listener, certificate);
        using var http = new HttpClient(trust.Handler());
        var said = await http.GetStringAsync($"https://{host}:{((IPEndPoint)listener.LocalEndpoint).Port}/");
        await serving;
        return said;
    }

    private static async Task ServeAsync(TcpListener listener, SslStreamCertificateContext certificate)
    {
        using var client = await listener.AcceptTcpClientAsync();
        await using var tls = new SslStream(client.GetStream());
        try
        {
            await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificateContext = certificate });
            _ = await tls.ReadAsync(new byte[4096]);
            await tls.WriteAsync("HTTP/1.1 200 OK\r\nContent-Length: 5\r\nConnection: close\r\n\r\nhello"u8.ToArray());
        }
        catch (Exception refused) when (refused is IOException or System.Security.Authentication.AuthenticationException) { }
    }

    private static (X509Certificate2 Root, SslStreamCertificateContext Server) Authority(string address)
    {
        var (from, to) = (DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddDays(1));
        var rootKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var root = Request("CN=Root", rootKey, signs: true).CreateSelfSigned(from, to);
        var middleKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var middle = Request("CN=Intermediate", middleKey, signs: true).Create(root, from, to, [1]).CopyWithPrivateKey(middleKey);
        var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = Request("CN=Box", key, signs: false);
        var names = new SubjectAlternativeNameBuilder();
        names.AddIpAddress(IPAddress.Parse(address));
        request.CertificateExtensions.Add(names.Build());
        var server = request.Create(middle, from, to, [2]).CopyWithPrivateKey(key);
        return (root, SslStreamCertificateContext.Create(server, [middle], offline: true));
    }

    private static CertificateRequest Request(string name, ECDsa key, bool signs)
    {
        var request = new CertificateRequest(name, key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(signs, false, 0, true));
        return request;
    }
}
