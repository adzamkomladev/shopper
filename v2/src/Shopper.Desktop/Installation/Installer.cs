using System.Text.Json;
using Shopper.Desktop.Registers;

namespace Shopper.Desktop.Installation;

/// <summary>Install beside the running version. Only replacing the two-line active file changes what starts next.</summary>
internal sealed class Installer(string root)
{
    private readonly string _active = Path.Combine(root, "active");
    private readonly string _staging = Path.Combine(root, "staging");
    private readonly string _versions = Path.Combine(root, "versions");

    public static int Run(string[] args)
    {
        var root = Environment.GetEnvironmentVariable("SHOPPER_TILL_APP")
            ?? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Shopper Programs",
                "Till"
            );
        try
        {
            if (args.Length > 2 || (args[0] == "rollback" && args.Length != 1))
                throw new InvalidDataException("Use install [folder], manifest [folder] or rollback.");
            var folder = Path.GetFullPath(args.Length == 2 ? args[1] : AppContext.BaseDirectory);
            if (args[0] == "manifest")
                Package.List(folder);
            else
                new Installer(Path.GetFullPath(root)).Change(args[0] == "rollback" ? null : folder);
            return 0;
        }
        catch (Exception e)
            when (e is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            Console.Error.WriteLine(e.Message);
            return 1;
        }
    }

    private void Change(string? package)
    {
        var marker = Path.Combine(root, ".shopper-install");
        if (!File.Exists(marker))
        {
            if (package is null)
                throw new InvalidDataException("No installation to roll back.");
            if (
                Directory.Exists(root) && Directory.EnumerateFileSystemEntries(root).Any()
                || Path.GetFullPath(RegisterHome.DefaultFolder) == root
            )
                throw new InvalidDataException("Choose an empty program directory apart from the till data.");
            Directory.CreateDirectory(root);
            using var created = File.Open(marker, FileMode.CreateNew);
        }

        using var held = Take(marker);
        var active = File.Exists(_active) ? File.ReadAllLines(_active) : [];
        if (active.Length > 2 || active.Any(v => !Package.SafeVersion(v)))
            throw new InvalidDataException("The installed version list is damaged.");
        if (package is null)
        {
            if (active.Length != 2)
                throw new InvalidDataException("There is no previous version to go back to.");
            var old = Path.Combine(_versions, active[1]);
            Package.Read(old).Verify(old);
            Activate(active[1], active[0]);
            return;
        }

        var update = Package.Read(package);
        if (Directory.Exists(_staging))
            Directory.Delete(_staging, true);
        try
        {
            update.Stage(package, _staging);
            var current = active.FirstOrDefault();
            var installed = ValidPackage(current);
            if (
                installed?.Version == update.Version
                && installed.Files.Count == update.Files.Count
                && installed.Files.All(update.Files.Contains)
            )
                return;
            Directory.CreateDirectory(_versions);
            var name = update.Version;
            for (var i = 2; Directory.Exists(Path.Combine(_versions, name)); i++)
                name = $"{update.Version}_{i}";
            Directory.Move(_staging, Path.Combine(_versions, name));
            Launcher();
            Activate(name, installed is not null ? current : active.ElementAtOrDefault(1));
        }
        finally
        {
            if (Directory.Exists(_staging))
                Directory.Delete(_staging, true);
        }
    }

    private static FileStream Take(string path)
    {
        try
        {
            return new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException e)
        {
            throw new IOException("Another installation is in progress.", e);
        }
    }

    private Package? ValidPackage(string? current)
    {
        if (current is null)
            return null;
        var folder = Path.Combine(_versions, current);
        try
        {
            var package = Package.Read(folder);
            package.Verify(folder);
            return package;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or JsonException)
        {
            // Repair beside a damaged installation. Keep the last known good rollback target.
            return null;
        }
    }

    private void Activate(string version, string? previous)
    {
        var next = _active + ".new";
        File.WriteAllLines(next, previous is null ? [version] : [version, previous]);
        using (var file = File.OpenWrite(next))
            file.Flush(true);
        File.Move(next, _active, true);
    }

    private void Launcher()
    {
        var windows = OperatingSystem.IsWindows();
        var path = Path.Combine(root, windows ? "shopper-till.cmd" : "shopper-till");
        var script = windows
            ? """
                @echo off
                setlocal
                set "SHOPPER_TILL_APP=%~dp0"
                set /p version=<"%~dp0active"
                "%~dp0versions\%version%\shopper-till.exe" %*
                """
            : """
                #!/bin/sh
                set -eu
                SHOPPER_TILL_APP=$(CDPATH= cd -- "$(dirname -- "$0")" && pwd)
                export SHOPPER_TILL_APP
                read -r version < "$SHOPPER_TILL_APP/active"
                exec "$SHOPPER_TILL_APP/versions/$version/shopper-till" "$@"
                """;
        File.WriteAllText(path + ".new", script + "\n");
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(path + ".new", UnixFileMode.UserRead | UnixFileMode.UserExecute);
        File.Move(path + ".new", path, true);
    }
}
