using System.Net.Security;
using System.Security.Cryptography.X509Certificates;

namespace Shopper.Sync;

/// <summary>
/// Which server certificates a till accepts. A box in the shop signs its own, so the till pins the box's root the first
/// time it meets it; anything with a public name must chain to a public authority.
/// </summary>
public sealed class ServerTrust(string? pinnedPem)
{
    private readonly X509Certificate2? _root = pinnedPem is null ? null : X509Certificate2.CreateFromPem(pinnedPem);

    /// <param name="sent">What the server sent: its own certificate and the intermediate that signed it.</param>
    public bool Accepts(X509Certificate? certificate, X509Chain? sent, SslPolicyErrors errors)
    {
        if (errors == SslPolicyErrors.None)
            return true;
        // A wrong name or no certificate is refused whoever signed it.
        if (_root is null || certificate is null || errors != SslPolicyErrors.RemoteCertificateChainErrors)
            return false;
        using var chain = new X509Chain();
        chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        chain.ChainPolicy.CustomTrustStore.Add(_root);
        // These only help to find the way. Only the pinned root is trusted.
        if (sent is not null)
            chain.ChainPolicy.ExtraStore.AddRange(sent.ChainPolicy.ExtraStore);
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        return chain.Build(new X509Certificate2(certificate));
    }

    public SocketsHttpHandler Handler() =>
        new()
        {
            ConnectTimeout = TimeSpan.FromSeconds(5),
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            SslOptions =
            {
                RemoteCertificateValidationCallback = (_, certificate, sent, errors) => Accepts(certificate, sent, errors),
            },
        };

    /// <summary>What a person types as the server's address. The token travels here, so plain HTTP stays on this computer.</summary>
    public static Uri? Address(string typed, bool allowShop = false)
    {
        var text = typed.Trim().TrimEnd('/');
        if (!Uri.TryCreate(text.Contains("://") ? text : $"https://{text}", UriKind.Absolute, out var address))
            return null;
        var secure = address.Scheme == Uri.UriSchemeHttps || (address.Scheme == Uri.UriSchemeHttp && address.IsLoopback);
        if (!secure || address.UserInfo.Length != 0 || address.Query.Length != 0 || address.Fragment.Length != 0)
            return null;
        return address.AbsolutePath == "/" || allowShop && ShopCode(address) is not null ? address : null;
    }

    /// <summary>A hosted enrolment address identifies the shop in its path.</summary>
    public static string? ShopCode(Uri address) =>
        address.AbsolutePath.Split('/') is ["", "shop", { Length: > 0 and <= 80 } code]
        && code.All(c => char.IsAsciiLetterOrDigit(c) || c == '-')
            ? code
            : null;

    /// <summary>
    /// The root of a box on this network, or null for a server with a public name. This is the only request that trusts an
    /// unknown certificate; the enrolment code then proves the server is the shop's own.
    /// </summary>
    public static async Task<string?> PinAsync(Uri server, CancellationToken ct)
    {
        var onThisNetwork = server.HostNameType is UriHostNameType.IPv4 or UriHostNameType.IPv6 || server.Host.EndsWith(".local");
        if (server.Scheme != Uri.UriSchemeHttps || !onThisNetwork)
            return null;
        using var handler = new SocketsHttpHandler
        {
            SslOptions = { RemoteCertificateValidationCallback = (_, _, _, _) => true },
        };
        using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(5) };
        try
        {
            var pem = await http.GetStringAsync(new Uri(server, "/ca.crt"), ct);
            using var root = X509Certificate2.CreateFromPem(pem);
            var signs = root.Extensions.OfType<X509BasicConstraintsExtension>().Any(e => e.CertificateAuthority);
            return signs
                ? root.ExportCertificatePem()
                : throw new ServerRefused(0, "NOT_A_BOX", $"{server.Host} is not a Shopper box.");
        }
        catch (Exception failed) when (failed is HttpRequestException or TaskCanceledException)
        {
            throw new ServerUnreachable($"Nothing answered at {server.Host}. Check the box is on and on this network.", failed);
        }
        catch (System.Security.Cryptography.CryptographicException)
        {
            throw new ServerRefused(0, "NOT_A_BOX", $"{server.Host} is not a Shopper box.");
        }
    }
}
