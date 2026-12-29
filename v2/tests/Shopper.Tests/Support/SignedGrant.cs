using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace Shopper.Tests.Support;

/// <summary>v1's signed sign-in, written out apart from the box's own code so a change to the format shows.</summary>
public static class SignedGrant
{
    public static string Sign(string key, JsonObject claims) => Sign(key, claims.ToJsonString());

    public static string Sign(string key, string claims)
    {
        var body = Convert.ToBase64String(Encoding.UTF8.GetBytes(claims)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var mac = HMACSHA256.HashData(Encoding.UTF8.GetBytes(key), Encoding.UTF8.GetBytes(body));
        return $"{body}.{Convert.ToHexStringLower(mac)}";
    }

    public static JsonObject Read(string grant)
    {
        var body = grant[..grant.LastIndexOf('.')].Replace('-', '+').Replace('_', '/');
        return JsonNode.Parse(Convert.FromBase64String(body.PadRight((body.Length + 3) / 4 * 4, '=')))!.AsObject();
    }
}
