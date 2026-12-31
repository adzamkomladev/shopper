using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace Shopper.Tests.Support;

/// <summary>
/// One person's installation in a throwaway folder, changed only by running the till's own program: the published one
/// when SHOPPER_TILL names it, otherwise this checkout's build.
/// </summary>
public sealed class InstalledTill(string? data = null) : IDisposable
{
    private static readonly string Program = Environment.GetEnvironmentVariable("SHOPPER_TILL")
        ?? Path.GetFullPath(
            Path.Combine(AppContext.BaseDirectory, $"../../../../../src/Shopper.Desktop/bin/{Configuration}/net10.0/shopper-till")
        );

    private readonly string _folder = Directory.CreateTempSubdirectory("shopper-install-").FullName;

    private static string Configuration =>
        typeof(InstalledTill).Assembly.GetCustomAttribute<AssemblyConfigurationAttribute>()!.Configuration;

    public string App => Path.Combine(_folder, "app with a space");
    public string Data => data ?? Path.Combine(_folder, "local-data");
    public string Launcher => Path.Combine(App, "shopper-till");
    public string[] Active => File.ReadAllLines(Path.Combine(App, "active"));

    /// <summary>A copy of the whole real package, listed by the program inside it.</summary>
    public async Task<string> RealPackageAsync(string version)
    {
        var package = Path.Combine(_folder, $"real-{version}");
        var source = Path.GetDirectoryName(Program)!;
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var copy = Path.Combine(package, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
            File.Copy(file, copy);
        }
        await SucceedsAsync(Path.Combine(package, "shopper-till"), "manifest");
        Edit(package, manifest => manifest["version"] = version);
        return package;
    }

    /// <summary>Three small files, for the cases that never open a window.</summary>
    public async Task<string> SmallPackageAsync(string version)
    {
        var package = Path.Combine(_folder, $"small-{version}");
        Directory.CreateDirectory(Path.Combine(package, "Fonts"));
        await File.WriteAllTextAsync(Path.Combine(package, "shopper-till"), $"#!/bin/sh\necho {version}\n");
        await File.WriteAllTextAsync(Path.Combine(package, "library.so"), version);
        await File.WriteAllTextAsync(Path.Combine(package, "Fonts", "Geist.ttf"), "font");
        await SucceedsAsync(Program, "manifest", package);
        Edit(package, manifest => manifest["version"] = version);
        return package;
    }

    public static void Edit(string package, Action<JsonNode> change)
    {
        var path = Path.Combine(package, "manifest.json");
        var manifest = JsonNode.Parse(File.ReadAllText(path))!;
        change(manifest);
        File.WriteAllText(path, manifest.ToJsonString());
    }

    public Task InstallAsync(string package) => SucceedsAsync(Program, "install", package);

    public Task RollBackAsync() => SucceedsAsync(Program, "rollback");

    public async Task<string> RefusesAsync(params string[] arguments)
    {
        var (code, said) = await RunAsync(Program, arguments);
        Assert.True(code == 1, $"{code}: {said}");
        return said;
    }

    public async Task<string> SucceedsAsync(string program, params string[] arguments)
    {
        var (code, said) = await RunAsync(program, arguments);
        Assert.True(code == 0, $"{code}: {said}");
        return said;
    }

    private async Task<(int Code, string Said)> RunAsync(string program, string[] arguments)
    {
        using var process = Start(program, arguments);
        var (output, error) = (process.StandardOutput.ReadToEndAsync(), process.StandardError.ReadToEndAsync());
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        try
        {
            await process.WaitForExitAsync(limit.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill();
            await process.WaitForExitAsync();
        }
        return (process.ExitCode, await output + await error);
    }

    public Process StartInstall(string package) => Start(Program, "install", package);

    public Process Start(string program, params string[] arguments)
    {
        var start = new ProcessStartInfo(program, arguments)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = _folder,
        };
        start.Environment["HOME"] = _folder;
        start.Environment["SHOPPER_TILL_APP"] = App;
        start.Environment["SHOPPER_TILL_HOME"] = Data;
        start.Environment["SHOPPER_V1_HOME"] = Path.Combine(_folder, "no older till");
        return Process.Start(start)!;
    }

    /// <summary>Every file and what is in it, to show that nothing moved.</summary>
    public static SortedDictionary<string, string> Everything(string folder) =>
        new(
            Directory
                .EnumerateFiles(folder, "*", SearchOption.AllDirectories)
                .ToDictionary(
                    file => Path.GetRelativePath(folder, file),
                    file => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)))
                ),
            StringComparer.Ordinal
        );

    public void Dispose()
    {
        Directory.Delete(_folder, recursive: true);
    }
}
