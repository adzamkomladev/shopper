using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Shopper.Desktop.Storage;

namespace Shopper.Tests.Support;

/// <summary>The folder v1 leaves on a till: its register file, its sealed secrets and its encrypted data after the golden day.</summary>
public sealed class OlderProfile : IDisposable
{
    public static readonly string Key = Golden.Data["identity"]!["databaseKey"]!.GetValue<string>();

    public string Folder { get; } = TestTill.NewFolder();
    public string Database => Path.Combine(Folder, "register.sqlite");

    public OlderProfile(Uri server)
    {
        File.Copy(Path.Combine(Golden.Folder, "till.db"), Database);
        var register = new JsonObject
        {
            ["upstream"] = server.ToString(),
            ["sqlitePath"] = Database,
            ["origins"] = new JsonArray("http://127.0.0.1"),
            ["port"] = 0,
            ["identity"] = new JsonObject
            {
                ["orgId"] = Golden.Id("orgId"),
                ["deviceId"] = Golden.Id("deviceId"),
                ["storeId"] = Golden.Id("storeId"),
                ["branchId"] = Golden.Id("branchId"),
                ["shopName"] = "Makola Fresh Market",
                ["registerName"] = "Front till",
            },
            ["session"] = null,
            ["receiptCodes"] = new JsonObject { ["branchCode"] = "BR01", ["deviceCode"] = "T01" },
        };
        File.WriteAllText(Path.Combine(Folder, "register.json"), register.ToJsonString());
        Seal(Key);
    }

    /// <summary>As Electron's safeStorage does it without a keyring.</summary>
    public void Seal(string databaseKey)
    {
        var secrets = new JsonObject
        {
            ["v"] = 1,
            ["databaseKey"] = databaseKey,
            ["deviceToken"] = Golden.Data["identity"]!["deviceToken"]!.GetValue<string>(),
        };
        using var aes = Aes.Create();
        aes.Key = Rfc2898DeriveBytes.Pbkdf2("peanuts"u8, "saltysalt"u8, 1, HashAlgorithmName.SHA1, 16);
        var body = aes.EncryptCbc(Encoding.UTF8.GetBytes(secrets.ToJsonString()), Encoding.ASCII.GetBytes(new string(' ', 16)));
        File.WriteAllBytes(Path.Combine(Folder, "register.secret"), [.. "v10"u8, .. body]);
    }

    /// <summary>Every row of every table, to compare one file with another.</summary>
    public static Dictionary<string, List<string>> Everything(string path)
    {
        using var db = LocalStore.Connect(path, Key);
        return Everything(db);
    }

    public static Dictionary<string, List<string>> Everything(SqliteConnection db) =>
        TestTill
            .Rows(db, "SELECT name FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'product_search%' ORDER BY name")
            .ToDictionary(table => table, table => TestTill.Rows(db, $"SELECT * FROM {table} ORDER BY 1, 2, 3"));

    public string Fingerprint() =>
        string.Join(
            '\n',
            Directory
                .GetFiles(Folder)
                .Order()
                .Select(f => $"{Path.GetFileName(f)} {Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f)))}")
        );

    public void Dispose() => Directory.Delete(Folder, recursive: true);
}
