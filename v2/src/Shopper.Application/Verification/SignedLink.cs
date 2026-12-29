using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace Shopper.Application.Verification;

/// <summary>V1 statements and review invitations sign the encoded payload, including its millisecond expiry.</summary>
internal static class SignedLink
{
    internal static string Create<T>(string secret, T payload, JsonTypeInfo<T> type)
    {
        var body = Base64Url.EncodeToString(JsonSerializer.SerializeToUtf8Bytes(payload, type));
        return $"{body}.{Mac(secret, body)}";
    }

    internal static T? Read<T>(string? secret, string token, JsonTypeInfo<T> type)
        where T : class
    {
        var cut = token.IndexOf('.');
        if (
            secret is not { Length: >= 32 }
            || cut < 1
            || token.Length > 1024
            || !CryptographicOperations.FixedTimeEquals(
                Encoding.UTF8.GetBytes(Mac(secret, token[..cut])),
                Encoding.UTF8.GetBytes(token[(cut + 1)..])
            )
        )
            return null;
        try
        {
            return JsonSerializer.Deserialize(Base64Url.DecodeFromChars(token.AsSpan(0, cut)), type);
        }
        catch (Exception malformed) when (malformed is FormatException or JsonException)
        {
            return null;
        }
    }

    private static string Mac(string key, string body) =>
        Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(key), Encoding.ASCII.GetBytes(body)));
}
