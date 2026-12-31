using System.Reflection;

namespace Shopper.Apps.Aster.Setup;

public static class Build
{
    // Trust is stamped into the distribution, never supplied by a box configuration file.
    internal static readonly string? LicenceIssuer = typeof(Build)
        .Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
        .Single(a => a.Key == "ShopperLicenceIssuer")
        .Value;

    /// <summary>The project's version, stamped by the build.</summary>
    public static readonly string Version = typeof(Build)
        .Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!
        .InformationalVersion.Split('+')[0];
}

public static class Paths
{
    /// <summary>In development the project folder, so Vite's hot file and new builds are seen without a rebuild.</summary>
    public static readonly string Content =
        Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT") == "Development"
            ? Directory.GetCurrentDirectory()
            : AppContext.BaseDirectory;
}
