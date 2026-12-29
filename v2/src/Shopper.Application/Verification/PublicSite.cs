using System.Security.Cryptography;
using System.Text;

namespace Shopper.Application.Verification;

/// <summary>Links use the configured public address, never the incoming Host header.</summary>
public sealed record PublicSite(Uri? Origin, string? LinkSecret, Uri Mail, string? Key, string? From)
{
    public bool CanRegister =>
        Origin is not null && LinkSecret is { Length: >= 32 } && Key is { Length: > 0 } && From is { Length: > 0 };

    public string Token(string purpose, Guid id, string? suffix = null) =>
        Convert.ToHexStringLower(
            HMACSHA256.HashData(
                Encoding.UTF8.GetBytes(LinkSecret!),
                Encoding.UTF8.GetBytes($"shopper:{purpose}:{id}" + (suffix is null ? "" : $":{suffix}"))
            )
        );
}
