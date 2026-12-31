using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Shopper.Desktop.Storage;

namespace Shopper.Desktop.Registers;

/// <summary>
/// Opens the secrets v1 sealed with Electron's safeStorage. On Windows that is AES-GCM under a key Chromium keeps in
/// "Local State", itself sealed by DPAPI. On Linux v1 ran only for development, with Chromium's fixed password.
/// </summary>
internal static class OlderSecrets
{
    private const int PrefixBytes = 3; // "v10"
    private const int NonceBytes = 12;
    private const int TagBytes = 16;

    public static RegisterSecrets Read(string folder)
    {
        var path = Path.Combine(folder, "register.secret");
        try
        {
            var held = File.ReadAllBytes(path);
            var plain = OperatingSystem.IsWindows() ? Windows(folder, held) : Development(held);
            var secrets = JsonNode.Parse(plain)!;
            return new RegisterSecrets(secrets["databaseKey"]!.GetValue<string>(), secrets["deviceToken"]!.GetValue<string>());
        }
        catch (Exception unreadable)
            when (unreadable
                    is IOException
                        or CryptographicException
                        or JsonException
                        or FormatException
                        or NullReferenceException
                        or ArgumentException
            )
        {
            throw new LocalStoreException(
                "The older till's secrets cannot be opened. Sign in to Windows as the person who set it up, then try again.",
                unreadable
            );
        }
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static byte[] Windows(string folder, byte[] held)
    {
        var state = JsonNode.Parse(File.ReadAllText(Path.Combine(folder, "Local State")))!;
        // The key is stored as "DPAPI" followed by the sealed bytes.
        var wrapped = Convert.FromBase64String(state["os_crypt"]!["encrypted_key"]!.GetValue<string>())[5..];
        return OpenGcm(ProtectedData.Unprotect(wrapped, null, DataProtectionScope.CurrentUser), held);
    }

    internal static byte[] OpenGcm(byte[] key, byte[] held)
    {
        var body = held.AsSpan(PrefixBytes);
        var plain = new byte[body.Length - NonceBytes - TagBytes];
        using var aes = new AesGcm(key, TagBytes);
        aes.Decrypt(body[..NonceBytes], body[NonceBytes..^TagBytes], body[^TagBytes..], plain);
        return plain;
    }

    internal static byte[] Development(byte[] held)
    {
        using var aes = Aes.Create();
        aes.Key = Rfc2898DeriveBytes.Pbkdf2("peanuts"u8, "saltysalt"u8, 1, HashAlgorithmName.SHA1, 16);
        return aes.DecryptCbc(held.AsSpan(PrefixBytes), Encoding.ASCII.GetBytes(new string(' ', 16)));
    }
}
