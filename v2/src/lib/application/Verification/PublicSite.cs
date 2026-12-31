using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Shopper.Application.Verification;

/// <summary>Links use the configured public address, never the incoming Host header.</summary>
public sealed record PublicSite(Uri? Origin, string? LinkSecret, Uri Mail, string? Key, string? From)
{
    public bool Hosted { get; init; } = Origin is not null;
    public Uri? Storefront { get; init; } = Origin;

    public bool CanRegister =>
        Origin is not null && LinkSecret is { Length: >= 32 } && Key is { Length: > 0 } && From is { Length: > 0 };

    public string Token(string purpose, Guid id, string? suffix = null) =>
        Digest($"shopper:{purpose}:{id}" + (suffix is null ? "" : $":{suffix}"));

    internal string IdentityFingerprint(string type, string number) => Digest($"shopper:kyc-id:{type}:{number}");

    // V1 derives a new code for each send. A retried job can repeat that send without storing the code.
    public string Code(string purpose, Guid id, int send)
    {
        var prefix = Token(purpose, id, send.ToString(CultureInfo.InvariantCulture)).AsSpan(0, 8);
        return (uint.Parse(prefix, NumberStyles.HexNumber, CultureInfo.InvariantCulture) % 1_000_000).ToString(
            "D6",
            CultureInfo.InvariantCulture
        );
    }

    private string Digest(string text) =>
        Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(LinkSecret!), Encoding.UTF8.GetBytes(text)));
}
