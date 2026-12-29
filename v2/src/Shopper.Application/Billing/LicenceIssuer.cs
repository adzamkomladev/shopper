using System.Buffers.Text;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using NSec.Cryptography;
using Shopper.Domain;

namespace Shopper.Application.Billing;

public sealed record MachineRequest(string Machine, string Key);

/// <summary>V1 lic/1. The issuer signs the ordered JSON values, independently of how PostgreSQL orders the object.</summary>
public sealed class LicenceIssuer : IDisposable
{
    private readonly Key? _key;

    public LicenceIssuer(string? jwk)
    {
        if (string.IsNullOrEmpty(jwk))
            return;
        var json = JsonNode.Parse(jwk)!;
        if ((string?)json["kty"] != "OKP" || (string?)json["crv"] != "Ed25519" || (string?)json["d"] is not { } secret)
            throw new InvalidOperationException("Configure the Ed25519 issuer key as a private JWK.");
        _key = Key.Import(SignatureAlgorithm.Ed25519, Base64Url.DecodeFromChars(secret), KeyBlobFormat.RawPrivateKey);
        if (Base64Url.EncodeToString(_key.PublicKey.Export(KeyBlobFormat.RawPublicKey)) != (string?)json["x"])
            throw new InvalidOperationException("The issuer’s public key does not match.");
    }

    public bool Available => _key is not null;

    public static MachineRequest Decode(string? code)
    {
        if (code?.Trim() is { Length: > 0 and <= 2048 } text && Base64Url.IsValid(text))
        {
            try
            {
                using var document = JsonDocument.Parse(Base64Url.DecodeFromChars(text));
                var root = document.RootElement;
                if (
                    root.ValueKind == JsonValueKind.Object
                    && root.TryGetProperty("machine", out var device)
                    && device.ValueKind == JsonValueKind.String
                    && device.GetString() is { Length: 64 } machine
                    && machine.All(char.IsAsciiHexDigitLower)
                    && root.TryGetProperty("key", out var field)
                    && field.ValueKind == JsonValueKind.String
                    && field.GetString() is { Length: 43 } key
                    && Base64Url.IsValid(key)
                )
                    return new MachineRequest(machine, key);
            }
            catch (JsonException)
            {
                // A code pasted by the owner may be cut short.
            }
        }
        throw new RuleException("INVALID_CODE", "Paste the complete request code shown on the box.");
    }

    public JsonObject Issue(Guid org, Guid id, string site, MachineRequest box, int terminals, string until, DateTimeOffset now)
    {
        if (_key is null)
            throw new RuleException("UNAVAILABLE", "The licence issuer is not configured.");
        var issued = IsoTime.Format(now);
        var values = FormattableString.Invariant(
            $"""["lic/1","{id}","{org}","{SiteText(site)}","{box.Machine}","{box.Key}",{terminals},"{issued}","{until}"]"""
        );
        var signature = SignatureAlgorithm.Ed25519.Sign(_key, Encoding.UTF8.GetBytes(values));
        return new JsonObject
        {
            ["format"] = "lic/1",
            ["id"] = id.ToString(),
            ["org"] = org.ToString(),
            ["site"] = site,
            ["machine"] = box.Machine,
            ["key"] = box.Key,
            ["terminals"] = terminals,
            ["issuedAt"] = issued,
            ["maintenanceUntil"] = until,
            ["signature"] = Base64Url.EncodeToString(signature),
        };
    }

    // The site is the only free text in lic/1. JSON.stringify writes all other Unicode literally,
    // including non-BMP characters, whereas the relaxed .NET encoder still escapes some of them.
    private static string SiteText(string site)
    {
        var text = new StringBuilder();
        foreach (var c in site)
        {
            switch (c)
            {
                case '"':
                    text.Append("\\\"");
                    break;
                case '\\':
                    text.Append("\\\\");
                    break;
                case '\b':
                    text.Append("\\b");
                    break;
                case '\t':
                    text.Append("\\t");
                    break;
                case '\n':
                    text.Append("\\n");
                    break;
                case '\f':
                    text.Append("\\f");
                    break;
                case '\r':
                    text.Append("\\r");
                    break;
                case < ' ':
                    text.Append($"\\u{(int)c:x4}");
                    break;
                default:
                    text.Append(c);
                    break;
            }
        }
        return text.ToString();
    }

    public void Dispose() => _key?.Dispose();
}
