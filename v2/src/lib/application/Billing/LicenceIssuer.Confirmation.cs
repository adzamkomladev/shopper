using System.Buffers.Text;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Npgsql;
using NSec.Cryptography;
using Shopper.Domain;
using Shopper.Domain.Audit;
using Shopper.Persistence;

namespace Shopper.Application.Billing;

public sealed partial class LicenceIssuer
{
    public sealed record Proof(Guid Organization, Guid Licence, string Machine, string BoxKey, string Until);

    // Check both the issuer's signature on lic/1 and the box signature on the fresh request before reading a tenant.
    public Proof? Authenticate(string encoded, string path, string at, string signature)
    {
        if (
            _key is null
            || !Base64Url.IsValid(encoded)
            || signature.Length != 86
            || !Base64Url.IsValid(signature)
            || !DateTimeOffset.TryParse(at, CultureInfo.InvariantCulture, out var time)
            || (DateTimeOffset.UtcNow - time).Duration() > TimeSpan.FromMinutes(5)
        )
            return null;
        try
        {
            var file = BoxLicence.Parse(Base64Url.DecodeFromChars(encoded));
            if (
                file is null
                || (string?)file["format"] != "lic/1"
                || !BoxLicence.Verified(_key.PublicKey, file, BoxLicence.Message(file))
                || !Guid.TryParse((string?)file["id"], out var id)
                || !Guid.TryParse((string?)file["org"], out var org)
                || (string?)file["key"] is not { Length: 43 } key
                || !Base64Url.IsValid(key)
            )
                return null;
            var signer = PublicKey.Import(SignatureAlgorithm.Ed25519, Base64Url.DecodeFromChars(key), KeyBlobFormat.RawPublicKey);
            return SignatureAlgorithm.Ed25519.Verify(signer, CheckMessage(path, at), Base64Url.DecodeFromChars(signature))
                ? new Proof(org, id, (string)file["machine"]!, key, (string)file["maintenanceUntil"]!)
                : null;
        }
        catch (Exception e) when (e is JsonException or FormatException or InvalidOperationException or OverflowException)
        {
            return null;
        }
    }

    internal static byte[] CheckMessage(string path, string at) =>
        Encoding.UTF8.GetBytes(CanonicalJson.Write(new JsonArray("POST", path, at, CanonicalJson.Sha256("{}"))));

    public async Task<JsonObject?> ConfirmAsync(NpgsqlDataSource source, Proof proof, CancellationToken ct)
    {
        await using var db = await source.OpenConnectionAsync(ct);
        // Offline-issued licences may predate the purchase table. A move still revokes the old machine.
        var row = await db.FirstAsync(
            $"""
            SELECT EXISTS (SELECT FROM licence_revocation WHERE org_id={proof.Organization} AND licence_id={proof.Licence}),
              (SELECT licence::text FROM licence_purchase WHERE org_id={proof.Organization} AND licence_id={proof.Licence}
                AND machine={proof.Machine} AND status='paid' AND licence->>'key'={proof.BoxKey}
                AND (licence->>'maintenanceUntil')::date > {proof.Until}::date)
            """,
            r => (Moved: r.GetBoolean(0), Renewal: r.Text(1)),
            ct
        );
        if (row.Moved)
            return null;
        var at = IsoTime.Format(DateTimeOffset.UtcNow);
        var message = CanonicalJson.Write(new JsonArray("confirm", proof.Licence.ToString(), at));
        var result = new JsonObject
        {
            ["licence"] = proof.Licence.ToString(),
            ["confirmedAt"] = at,
            ["signature"] = Base64Url.EncodeToString(SignatureAlgorithm.Ed25519.Sign(_key!, Encoding.UTF8.GetBytes(message))),
        };
        if (row.Renewal is { } renewed)
            result["renewed"] = JsonNode.Parse(renewed);
        return result;
    }
}
