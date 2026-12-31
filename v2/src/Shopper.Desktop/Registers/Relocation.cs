using System.Buffers.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using NSec.Cryptography;
using Shopper.Contracts;
using Shopper.Domain;
using Shopper.Sync;

namespace Shopper.Desktop.Registers;

/// <summary>V1 reloc/1. Only a destination signed by the configured issuer can receive the one-use claim.</summary>
internal sealed class Relocation(RegisterHome home, RegisterFile register)
{
    private bool _claimed;

    public async Task FollowAsync(JsonElement message, CancellationToken ct)
    {
        if (_claimed)
            throw Restart();
        if (
            Environment.GetEnvironmentVariable("SHOPPER_RELOCATION_ISSUER") is not { Length: > 0 } issuer
            || message.ValueKind != JsonValueKind.Object
        )
            return;
        var upstream = Field(message, "upstream");
        var code = Field(message, "code");
        var expires = Field(message, "expiresAt");
        var signature = Field(message, "signature");
        if (
            Field(message, "format") != "reloc/1"
            || Field(message, "orgId") != register.OrgId.ToString()
            || Field(message, "deviceId") != register.DeviceId.ToString()
            || upstream is null
            || ServerTrust.Address(upstream) is not { } destination
            || destination.UserInfo != ""
            || destination.Query != ""
            || destination.Fragment != ""
            || code is not { Length: > 0 and <= 256 }
            || !DateTimeOffset.TryParse(expires, out var end)
            || end <= DateTimeOffset.UtcNow
            || signature is not { Length: 86 }
            || !Base64Url.IsValid(signature)
        )
            return;
        using var key = JsonDocument.Parse(issuer);
        var jwk = key.RootElement;
        if (
            Field(jwk, "kty") != "OKP"
            || Field(jwk, "crv") != "Ed25519"
            || Field(jwk, "x") is not { Length: 43 } x
            || !Base64Url.IsValid(x)
        )
            return;
        var algorithm = SignatureAlgorithm.Ed25519;
        var publicKey = PublicKey.Import(algorithm, Base64Url.DecodeFromChars(x), KeyBlobFormat.RawPublicKey);
        var fields = new JsonArray("reloc/1", register.OrgId.ToString(), register.DeviceId.ToString(), upstream, code, expires);
        var signed = JsonSerializer.SerializeToUtf8Bytes(fields, DomainJson.Default.JsonNode);
        if (!algorithm.Verify(publicKey, signed, Base64Url.DecodeFromChars(signature)))
            return;
        var certificate = await ServerTrust.PinAsync(destination, ct);
        using var client = new ShopClient(destination, new ServerTrust(certificate));
        var accepted = await client.RelocateAsync(new RelocateRequest(register.OrgId, register.DeviceId, code), ct);
        if (
            accepted.DeviceId != register.DeviceId
            || accepted.StoreId != register.StoreId
            || accepted.BranchId != register.BranchId
            || accepted.ReceiptCodes != register.ReceiptCodes
        )
            throw new ServerRefused(
                423,
                "MOVING",
                "Register details changed during the move. Keep this till and contact support."
            );
        var secrets = Sealing.Open(register.Secrets) with { DeviceToken = accepted.DeviceToken };
        home.Save(register with { Server = destination, ServerCertificate = certificate, Secrets = Sealing.Seal(secrets) });
        _claimed = true;
        throw Restart();
    }

    private static ServerRefused Restart() =>
        new(423, "MOVED", "Your shop has moved. Restart Shopper to send the work on this till.");

    private static string? Field(JsonElement json, string key) =>
        json.TryGetProperty(key, out var property) && property.ValueKind == JsonValueKind.String ? property.GetString() : null;
}
