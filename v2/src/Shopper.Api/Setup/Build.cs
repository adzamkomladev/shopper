using System.Reflection;

namespace Shopper.Api.Setup;

public static class Build
{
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
