using System.Text.Json;
using System.Text.Json.Serialization;
using Shopper.Contracts;

namespace Shopper.Desktop.Registers;

/// <summary>What stays secret on this computer: the key of the till's data and its credential towards the server.</summary>
public sealed record RegisterSecrets(string DatabaseKey, string DeviceToken);

/// <summary>What this till is: its shop, its server and, sealed by the operating system, its secrets.</summary>
public sealed record RegisterFile(
    int V,
    Uri Server,
    string? ServerCertificate,
    Guid OrgId,
    Guid DeviceId,
    Guid BranchId,
    Guid StoreId,
    string ShopName,
    string BranchName,
    string RegisterName,
    ReceiptCodes ReceiptCodes,
    byte[] Secrets
);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true)]
[JsonSerializable(typeof(RegisterFile))]
[JsonSerializable(typeof(RegisterSecrets))]
internal sealed partial class RegisterJson : JsonSerializerContext;

/// <summary>The folder a till keeps everything in. Only one Shopper may use it at a time.</summary>
public sealed class RegisterHome : IDisposable
{
    private readonly FileStream _lock;

    private RegisterHome(string folder, FileStream held)
    {
        Folder = folder;
        _lock = held;
    }

    public string Folder { get; }
    public string Database => Path.Combine(Folder, "register.sqlite");
    private string File => Path.Combine(Folder, "register.json");

    public static string DefaultFolder =>
        Environment.GetEnvironmentVariable("SHOPPER_TILL_HOME")
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Shopper Till");

    /// <summary>Null when another Shopper holds the folder: two would hand out the same receipt numbers.</summary>
    public static RegisterHome? Take(string folder)
    {
        Directory.CreateDirectory(folder);
        if (!OperatingSystem.IsWindows())
            System.IO.File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        try
        {
            var held = new FileStream(
                Path.Combine(folder, "in-use"),
                FileMode.OpenOrCreate,
                FileAccess.ReadWrite,
                FileShare.None
            );
            return new RegisterHome(folder, held);
        }
        catch (IOException)
        {
            return null;
        }
    }

    public RegisterFile? Read()
    {
        if (!System.IO.File.Exists(File))
            return null;
        try
        {
            return JsonSerializer.Deserialize(System.IO.File.ReadAllBytes(File), RegisterJson.Default.RegisterFile);
        }
        catch (JsonException damaged)
        {
            throw new Storage.LocalStoreException($"{File} is damaged. Restore it, or enrol this till again.", damaged);
        }
    }

    public void Save(RegisterFile register) =>
        WriteDurably(File, JsonSerializer.SerializeToUtf8Bytes(register, RegisterJson.Default.RegisterFile));

    public void Dispose() => _lock.Dispose();

    /// <summary>Written beside the target, flushed, then renamed over it: a crash leaves the old file or the new one.</summary>
    internal static void WriteDurably(string path, byte[] content)
    {
        var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        var draft = $"{path}.new";
        using (var stream = new FileStream(draft, options))
        {
            stream.Write(content);
            stream.Flush(flushToDisk: true);
        }
        System.IO.File.Move(draft, path, overwrite: true);
    }
}
