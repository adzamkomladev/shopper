using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Shopper.Desktop.Installation;

/// <summary>A local package inventory. Its digests check the copy, not the identity of the publisher.</summary>
internal sealed record Package(string Version, string Platform, Dictionary<string, string> Files)
{
    internal const string Manifest = "manifest.json";
    internal static string Program => OperatingSystem.IsWindows() ? "shopper-till.exe" : "shopper-till";

    internal static void List(string source)
    {
        var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
            IgnoreInaccessible = false,
        };
        foreach (var file in Directory.EnumerateFiles(source, "*", options).Order(StringComparer.Ordinal))
        {
            var name = Path.GetRelativePath(source, file).Replace(Path.DirectorySeparatorChar, '/');
            if (name != Manifest)
                files.Add(name, Digest(file));
        }
        var package = new Package(Till.Version, RuntimeInformation.RuntimeIdentifier, files);
        package.Check();
        package.Save(source);
    }

    internal static Package Read(string folder)
    {
        var bytes = File.ReadAllBytes(Path.Combine(folder, Manifest));
        var package = JsonSerializer.Deserialize(bytes, InstallJson.Default.Package)
            ?? throw new InvalidDataException("The package inventory is empty.");
        package.Check();
        return package;
    }

    private void Check()
    {
        if (Platform != RuntimeInformation.RuntimeIdentifier || !SafeVersion(Version) || !Files.ContainsKey(Program))
            throw new InvalidDataException("Check the till version, program and platform.");
        foreach (var name in Files.Keys)
            if (
                name.Equals(Manifest, StringComparison.OrdinalIgnoreCase)
                || name.Contains('\\')
                || name.Contains(':')
                || name.Split('/').Any(part => part is "" or "." or ".." || part.EndsWith(' ') || part.EndsWith('.'))
            )
                throw new InvalidDataException("The package contains an invalid path.");
    }

    internal static bool SafeVersion(string version) =>
        version is { Length: > 0 and <= 100 }
        && char.IsAsciiDigit(version[0])
        && !version.EndsWith('.')
        && version.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_');

    internal void Stage(string source, string staging)
    {
        Directory.CreateDirectory(staging);
        foreach (var name in Files.Keys)
        {
            var path = Path.Combine(staging, name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var input = File.OpenRead(Path.Combine(source, name));
            using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
            input.CopyTo(output);
            output.Flush(true);
        }
        Verify(staging);
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(Path.Combine(staging, Program), UnixFileMode.UserRead | UnixFileMode.UserExecute);
        Save(staging);
    }

    internal void Verify(string folder)
    {
        foreach (var file in Files)
            if (!Digest(Path.Combine(folder, file.Key)).Equals(file.Value, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"The package copy of {file.Key} is damaged.");
    }

    private void Save(string folder)
    {
        using var output = File.Create(Path.Combine(folder, Manifest));
        JsonSerializer.Serialize(output, this, InstallJson.Default.Package);
        output.Flush(true);
    }

    private static string Digest(string file)
    {
        using var input = File.OpenRead(file);
        return Convert.ToHexString(SHA256.HashData(input));
    }
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    RespectNullableAnnotations = true,
    RespectRequiredConstructorParameters = true
)]
[JsonSerializable(typeof(Package))]
internal sealed partial class InstallJson : JsonSerializerContext;
