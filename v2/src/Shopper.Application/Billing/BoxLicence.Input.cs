using System.Buffers.Text;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using NSec.Cryptography;
using Shopper.Domain.Audit;

namespace Shopper.Application.Billing;

public sealed partial class BoxLicence
{
    public string Request()
    {
        var machine = Machine();
        Directory.CreateDirectory(directory);
        if (!File.Exists(Path.Combine(directory, "box.key")))
        {
            if (File.Exists(Path.Combine(directory, "licence.json")))
                throw new InvalidOperationException("Restore the box key before requesting another licence.");
            using var key = Key.Create(
                SignatureAlgorithm.Ed25519,
                new KeyCreationParameters { ExportPolicy = KeyExportPolicies.AllowPlaintextExport }
            );
            Save(
                "box.key",
                new JsonObject
                {
                    ["kty"] = "OKP",
                    ["crv"] = "Ed25519",
                    ["x"] = Base64Url.EncodeToString(key.PublicKey.Export(KeyBlobFormat.RawPublicKey)),
                    ["d"] = Base64Url.EncodeToString(key.Export(KeyBlobFormat.RawPrivateKey)),
                    ["key_ops"] = new JsonArray("sign"),
                    ["ext"] = true,
                },
                false
            );
        }
        var request = new JsonObject { ["machine"] = machine, ["key"] = LocalKey() };
        return Base64Url.EncodeToString(Encoding.UTF8.GetBytes(request.ToJsonString()));
    }

    public bool Accept(ReadOnlySpan<byte> bytes, bool confirmation)
    {
        if (Parse(bytes) is not { } input)
            return false;
        if (confirmation)
        {
            if (
                Load("licence.json") is not { } file
                || !Genuine(file)
                || LastContact(file, input) <= LastContact(file, Load("confirmation.json"))
            )
                return false;
            Save("confirmation.json", input, true);
            return true;
        }
        if (!Genuine(input))
            return false;
        var current = Load("licence.json");
        if (
            current is not null
            && Genuine(current)
            && (
                (string?)input["id"] != (string?)current["id"]
                || string.CompareOrdinal((string?)input["maintenanceUntil"], (string?)current["maintenanceUntil"]) < 0
            )
        )
            return false;
        Save("licence.json", input, true);
        return true;
    }

    private string Machine()
    {
        var value = File.ReadAllText(machineFile).Trim();
        return value.Length > 0 ? CanonicalJson.Sha256(value) : throw new InvalidOperationException("Missing machine ID.");
    }

    private string LocalKey()
    {
        using var local = OpenKey();
        return Base64Url.EncodeToString(local.PublicKey.Export(KeyBlobFormat.RawPublicKey));
    }

    private Key OpenKey()
    {
        var key = Load("box.key");
        if (key is null || (string?)key["d"] is not { Length: 43 } secret || !Base64Url.IsValid(secret))
            throw new InvalidOperationException("Restore the box key.");
        var local = Key.Import(SignatureAlgorithm.Ed25519, Base64Url.DecodeFromChars(secret), KeyBlobFormat.RawPrivateKey);
        var expected = Base64Url.EncodeToString(local.PublicKey.Export(KeyBlobFormat.RawPublicKey));
        if (expected == (string?)key["x"])
            return local;
        local.Dispose();
        throw new InvalidOperationException("Mismatched box key.");
    }

    private void Save(string name, JsonObject file, bool replace)
    {
        var temporary = Path.Combine(directory, Guid.CreateVersion7().ToString());
        var options = new FileStreamOptions { Access = FileAccess.Write, Mode = FileMode.CreateNew };
        if (!OperatingSystem.IsWindows())
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        try
        {
            using (var stream = new FileStream(temporary, options))
            {
                stream.Write(Encoding.UTF8.GetBytes(file.ToJsonString()));
                stream.Flush(true);
            }
            File.Move(temporary, Path.Combine(directory, name), replace);
        }
        finally
        {
            File.Delete(temporary);
        }
    }
}
