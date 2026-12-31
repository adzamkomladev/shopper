using System.Buffers.Text;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using NSec.Cryptography;
using Shopper.Domain.Audit;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Billing;

/// <summary>Reads the installed v1 files on demand so check-in and machine replacement need no service restart.</summary>
public sealed partial class BoxLicence(string issuer, string directory, string machineFile)
{
    private readonly PublicKey _issuer = PublicKey.Import(
        SignatureAlgorithm.Ed25519,
        Base64Url.DecodeFromChars(issuer),
        KeyBlobFormat.RawPublicKey
    );
    private static readonly BoxTerms Locked = new(
        Guid.Empty,
        0,
        "Activate this box or check in with Shopper. The back office is read-only. Tills can still sell."
    );

    public BoxTerms Read()
    {
        try
        {
            var file = Load("licence.json");
            if (file is null || !Genuine(file))
                return Locked;
            var last = LastContact(file, Load("confirmation.json"));

            // Support expiry governs updates only. Sales and sync never consult these terms.
            var elapsed = DateTimeOffset.UtcNow - last;
            if (elapsed >= TimeSpan.FromDays(60))
                return Locked;
            var seats = (int)file["terminals"]!;
            return new BoxTerms(
                Guid.Parse((string)file["org"]!),
                seats,
                elapsed >= TimeSpan.FromDays(30)
                    ? $"Check in this box before {last.AddDays(60):yyyy-MM-dd} to keep editing."
                    : $"Box active · {seats} {(seats == 1 ? "register" : "registers")}"
            );
        }
        catch (Exception e)
            when (e
                    is IOException
                        or UnauthorizedAccessException
                        or FormatException
                        or InvalidOperationException
                        or OverflowException
            )
        {
            return Locked;
        }
    }

    private bool Genuine(JsonObject file) =>
        (string?)file["format"] == "lic/1"
        && (int?)file["terminals"] is > 0
        && Guid.TryParseExact((string?)file["org"], "D", out var org)
        && org != Guid.Empty
        && Verified(_issuer, file, Message(file))
        && (string?)file["machine"] == Machine()
        && (string?)file["key"] == LocalKey();

    private DateTimeOffset LastContact(JsonObject file, JsonObject? receipt)
    {
        var last = DateTimeOffset.Parse((string)file["issuedAt"]!, CultureInfo.InvariantCulture);
        return
            receipt is not null
            && receipt["licence"]?.ToString() == (string?)file["id"]
            && receipt["confirmedAt"] is JsonValue field
            && field.TryGetValue<string>(out var at)
            && DateTimeOffset.TryParse(at, CultureInfo.InvariantCulture, out var confirmed)
            && confirmed > last
            && Verified(_issuer, receipt, new JsonArray("confirm", (string?)file["id"], at))
            ? confirmed
            : last;
    }

    internal static JsonObject? Parse(ReadOnlySpan<byte> bytes) =>
        JsonNode.Parse(bytes, documentOptions: new JsonDocumentOptions { AllowDuplicateProperties = false }) as JsonObject;

    internal static JsonArray Message(JsonObject file) =>
        new(
            (string?)file["format"],
            (string?)file["id"],
            (string?)file["org"],
            (string?)file["site"],
            (string?)file["machine"],
            (string?)file["key"],
            (int?)file["terminals"],
            (string?)file["issuedAt"],
            (string?)file["maintenanceUntil"]
        );

    internal static bool Verified(PublicKey signer, JsonObject file, JsonArray message) =>
        file["signature"] is JsonValue field
        && field.TryGetValue<string>(out var signature)
        && signature.Length == 86
        && Base64Url.IsValid(signature)
        && SignatureAlgorithm.Ed25519.Verify(
            signer,
            Encoding.UTF8.GetBytes(CanonicalJson.Write(message)),
            Base64Url.DecodeFromChars(signature)
        );

    private JsonObject? Load(string name)
    {
        var path = Path.Combine(directory, name);
        try
        {
            return Parse(File.ReadAllBytes(path));
        }
        catch (Exception e) when (e is FileNotFoundException or JsonException)
        {
            return null;
        }
    }
}
