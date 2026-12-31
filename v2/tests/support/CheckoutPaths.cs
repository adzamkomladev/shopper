namespace Shopper.Tests.Support;

internal static class CheckoutPaths
{
    internal static readonly string Root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../.."));
    internal static readonly string Browser = Path.Combine(Root, "tests/apps/iris/browser");
    internal static readonly string Rose = Host("rose", "shopper");
    internal static readonly string Lily = Host("lily", "shopper-till");

    internal static string Host(string project, string executable)
    {
        var output = new DirectoryInfo(AppContext.BaseDirectory);
        return Path.Combine(Root, "src/apps", project, "bin", output.Parent!.Name, output.Name, executable);
    }
}
