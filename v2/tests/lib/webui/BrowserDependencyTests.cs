using System.Text.Json;
using Shopper.Tests.Support;

namespace Shopper.Tests.WebUi;

public sealed class BrowserDependencyTests
{
    [Theory]
    [InlineData("aster")]
    [InlineData("iris")]
    [InlineData("dahlia")]
    public void The_client_consumes_shared_browser_primitives_as_a_package(string app)
    {
        var path = Path.Combine(CheckoutPaths.Root, "src/apps", app);
        using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(path, "package.json")));
        Assert.Equal(
            "file:../../lib/webui",
            manifest.RootElement.GetProperty("dependencies").GetProperty("@shopper/v2-webui").GetString()
        );
        Assert.Contains(
            "@import '@shopper/v2-webui/theme.css'",
            File.ReadAllText(Path.Combine(path, "ClientApp/app.css")),
            StringComparison.Ordinal
        );
    }
}
