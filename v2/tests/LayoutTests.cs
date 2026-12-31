using System.Xml.Linq;

namespace Shopper.Tests;

/// <summary>The rules in AGENTS.md that a compiler does not check.</summary>
public sealed class LayoutTests
{
    [Theory]
    [InlineData("Aster")]
    [InlineData("Iris")]
    [InlineData("Dahlia")]
    public void Each_web_app_hosts_its_own_Inertia_pages(string name)
    {
        var app = Path.Combine(Support.CheckoutPaths.Root, "src/apps", name.ToLowerInvariant());
        var project = XDocument.Load(Path.Combine(app, $"Shopper.Apps.{name}.csproj"));
        Assert.Equal("Microsoft.NET.Sdk.Web", project.Root!.Attribute("Sdk")!.Value);
        Assert.Contains(project.Descendants("PackageReference"), p => p.Attribute("Include")?.Value == "Inertia.Net");
        var pages = Assert.Single(project.Descendants("InertiaPagesDirectory")).Value;
        Assert.Equal("ClientApp/pages", pages);
        Assert.NotEmpty(Directory.EnumerateFiles(Path.Combine(app, pages), "*.tsx", SearchOption.AllDirectories));
        Assert.Contains("@vite(\"ClientApp/app.tsx\")", File.ReadAllText(Path.Combine(app, "app.html")));
    }

    [Theory]
    [InlineData("apps")]
    [InlineData("lib")]
    public void Each_project_has_documentation_and_matching_tests(string group)
    {
        var projects = Directory.GetDirectories(Path.Combine(Support.CheckoutPaths.Root, "src", group));
        Assert.NotEmpty(projects);
        foreach (var project in projects)
        {
            Assert.True(File.Exists(Path.Combine(project, "README.md")), project);
            var tests = Path.Combine(Support.CheckoutPaths.Root, "tests", group, Path.GetFileName(project));
            Assert.NotEmpty(Directory.EnumerateFiles(tests, "*Tests.cs", SearchOption.AllDirectories));
        }
    }

    [Fact]
    public void No_source_file_is_longer_than_200_lines()
    {
        string[] skipped = ["bin", "obj", "node_modules", "wwwroot", "types"];
        var tooLong =
            from pattern in (string[])["*.cs", "*.ts", "*.tsx"]
            from folder in (string[])["src", "tests"]
            from file in Directory.EnumerateFiles(
                Path.Combine(Support.CheckoutPaths.Root, folder),
                pattern,
                SearchOption.AllDirectories
            )
            let path = Path.GetRelativePath(Support.CheckoutPaths.Root, file)
            where !path.Split(Path.DirectorySeparatorChar).Intersect(skipped).Any()
            let lines = File.ReadLines(file).Count()
            where lines > 200
            select $"{path}: {lines}";
        Assert.Empty(tooLong);
    }

    /// <summary>The direction of dependencies. The till never reaches the database, and the domain reaches nothing.</summary>
    [Theory]
    [InlineData("Domain", "")]
    [InlineData("Contracts", "Domain")]
    [InlineData("Persistence", "Domain")]
    [InlineData("Application", "Contracts Persistence")]
    [InlineData("Jobs", "Application")]
    [InlineData("Server", "Application Jobs")]
    [InlineData("Aster", "Server")]
    [InlineData("Iris", "Server")]
    [InlineData("Dahlia", "Server")]
    [InlineData("Rose", "Server")]
    [InlineData("Poppy", "Server")]
    [InlineData("Lotus", "Server")]
    [InlineData("Violet", "Server")]
    [InlineData("Sync", "Contracts")]
    [InlineData("Lily", "Domain Sync")]
    public void Projects_reference_only_what_they_may(string project, string allowed)
    {
        var group = project is "Aster" or "Lily" or "Iris" or "Dahlia" or "Rose" or "Poppy" or "Lotus" or "Violet"
            ? "Apps"
            : "Lib";
        var file = Path.Combine(
            Support.CheckoutPaths.Root,
            "src",
            group.ToLowerInvariant(),
            project.ToLowerInvariant(),
            $"Shopper.{group}.{project}.csproj"
        );
        var references = XDocument
            .Load(file)
            .Descendants("ProjectReference")
            .Select(r => Path.GetFileNameWithoutExtension(r.Attribute("Include")!.Value));
        Assert.Empty(references.Except(allowed.Split(' ').Select(name => $"Shopper.Lib.{name}")));
    }
}
