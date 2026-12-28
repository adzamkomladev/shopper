using System.Security.Cryptography;
using System.Text.Json;

namespace Shopper.Desktop.Registers;

/// <summary>
/// Windows seals the secrets to this user account (DPAPI), so a copied folder opens nowhere else. Linux is for
/// development: there only the file's permissions protect them.
/// </summary>
internal static class Sealing
{
    public static RegisterSecrets New(string deviceToken) =>
        new(Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32)), deviceToken);

    public static byte[] Seal(RegisterSecrets secrets)
    {
        var plain = JsonSerializer.SerializeToUtf8Bytes(secrets, RegisterJson.Default.RegisterSecrets);
        return OperatingSystem.IsWindows() ? ProtectedData.Protect(plain, null, DataProtectionScope.CurrentUser) : plain;
    }

    public static RegisterSecrets Open(byte[] held)
    {
        try
        {
            var plain = OperatingSystem.IsWindows() ? ProtectedData.Unprotect(held, null, DataProtectionScope.CurrentUser) : held;
            return JsonSerializer.Deserialize(plain, RegisterJson.Default.RegisterSecrets)!;
        }
        catch (Exception unreadable) when (unreadable is CryptographicException or JsonException)
        {
            throw new Storage.LocalStoreException(
                "Windows cannot unlock this till's data. Sign in to Windows as the person who set the till up.",
                unreadable
            );
        }
    }
}
