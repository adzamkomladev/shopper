using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Shopper.Contracts;
using Shopper.Desktop.Storage;

namespace Shopper.Desktop.Registers;

/// <summary>
/// Takes over from a v1 till on this computer: the same register, with its number, its basket, its open shift and its
/// waiting sales. Everything happens on a copy. v1's own files stay as they were until the copy is proven, and then only
/// its register file is set aside, so the two can never hand out the same receipt number.
/// </summary>
public static class OlderTill
{
    private const string RegisterFile = "register.json";

    /// <summary>Added to v1's register file once this version has taken over. Without the file, v1 asks to be enrolled.</summary>
    private const string SetAside = ".moved-to-v2";

    private const string Damaged = "The older till's data cannot be read. It was left as it is; call support.";

    /// <summary>Where v1 kept its register: Electron's folder for the product name.</summary>
    public static string DefaultFolder =>
        Environment.GetEnvironmentVariable("SHOPPER_V1_HOME")
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Shopper");

    /// <returns>Whether v1's register now lives in <paramref name="home"/>.</returns>
    public static bool MoveIn(RegisterHome home, string folder)
    {
        var source = Path.Combine(folder, RegisterFile);
        if (!File.Exists(source) || Read(source) is not { } older)
            return false;
        if (home.Read() is { } already)
        {
            // Stopped between taking over and setting v1's file aside: finish that.
            if (already.DeviceId != older.DeviceId)
                return false;
            File.Move(source, source + SetAside, overwrite: true);
            return true;
        }
        var secrets = OlderSecrets.Read(folder);
        Copy(older.Database, home.Database, secrets.DatabaseKey);
        home.Save(
            new RegisterFile(
                2,
                older.Server,
                older.Certificate,
                older.OrgId,
                older.DeviceId,
                older.BranchId,
                older.StoreId,
                older.ShopName,
                older.BranchName,
                older.RegisterName,
                older.Codes,
                Sealing.Seal(secrets)
            )
        );
        File.Move(source, source + SetAside, overwrite: true);
        return true;
    }

    /// <summary>
    /// The copy includes sales still in v1's write-ahead log. It is brought up
    /// to date and checked under a temporary name, so a failure leaves nothing that looks like a till.
    /// </summary>
    private static void Copy(string source, string target, string key)
    {
        if (!File.Exists(source))
            throw new LocalStoreException($"The older till's data is missing: {source}");
        var draft = target + ".new";
        File.Delete(draft);
        CopyFiles(source, draft);
        try
        {
            Upgrade(draft, key);
        }
        catch (SqliteException unreadable)
        {
            throw new LocalStoreException(Damaged, unreadable);
        }
        File.Move(draft, target, overwrite: true);
    }

    private static void Upgrade(string draft, string key)
    {
        using var db = LocalStore.Connect(draft, key);
        LocalSchema.Apply(db);
        var health = db.First($"PRAGMA integrity_check", r => r.GetString(0));
        var orphans = db.Query($"PRAGMA foreign_key_check", r => r.GetString(0));
        if (health != "ok" || orphans.Count > 0)
            throw new LocalStoreException(Damaged);
        // One file, with nothing left beside it to lose in the rename.
        db.First($"PRAGMA wal_checkpoint(TRUNCATE)", r => r.GetInt64(0));
        db.First($"PRAGMA journal_mode = DELETE", r => r.GetString(0));
    }

    /// <summary>v1 must be closed: a copy of files in use could miss a sale.</summary>
    private static void CopyFiles(string source, string draft)
    {
        try
        {
            using var held = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read);
            foreach (var suffix in (string[])["", "-wal"])
                if (File.Exists(source + suffix))
                    File.Copy(source + suffix, draft + suffix, overwrite: true);
        }
        catch (IOException inUse)
        {
            throw new LocalStoreException("Close the older Shopper first, then open this one again.", inUse);
        }
    }

    private static OlderRegister? Read(string path)
    {
        try
        {
            var file = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
            // Installed but never enrolled: there is nothing to take over.
            if (file["identity"] is not JsonObject identity)
                return null;
            Guid Id(string name) => identity[name]!.GetValue<Guid>();
            var names = file["receiptReference"];
            var codes = file["receiptCodes"];
            var branch = identity["branchName"]?.GetValue<string>() ?? names?["branchName"]?.GetValue<string>() ?? "";
            return new OlderRegister(
                Path.GetFullPath(file["sqlitePath"]!.GetValue<string>(), Path.GetDirectoryName(path)!),
                new Uri(file["upstream"]!.GetValue<string>()),
                file["ca"]?.GetValue<string>() is { } ca ? File.ReadAllText(ca) : null,
                Id("orgId"),
                Id("deviceId"),
                Id("branchId"),
                Id("storeId"),
                names?["orgName"]?.GetValue<string>() ?? identity["shopName"]?.GetValue<string>() ?? branch,
                branch,
                identity["registerName"]?.GetValue<string>() ?? names?["deviceName"]?.GetValue<string>() ?? "Till",
                new ReceiptCodes(codes?["branchCode"]?.GetValue<string>() ?? "", codes?["deviceCode"]?.GetValue<string>() ?? "")
            );
        }
        catch (Exception damaged)
            when (damaged is JsonException or FormatException or InvalidOperationException or NullReferenceException)
        {
            throw new LocalStoreException($"The older till's register file cannot be read: {path}", damaged);
        }
    }

    private sealed record OlderRegister(
        string Database,
        Uri Server,
        string? Certificate,
        Guid OrgId,
        Guid DeviceId,
        Guid BranchId,
        Guid StoreId,
        string ShopName,
        string BranchName,
        string RegisterName,
        ReceiptCodes Codes
    );
}
