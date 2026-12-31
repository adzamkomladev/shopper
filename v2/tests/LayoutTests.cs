using System.Xml.Linq;

namespace Shopper.Tests;

/// <summary>The rules in AGENTS.md that a compiler does not check.</summary>
public sealed class LayoutTests
{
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
    [InlineData("Iris", "Application Jobs")]
    [InlineData("Sync", "Contracts")]
    [InlineData("Lily", "Domain Sync")]
    public void Projects_reference_only_what_they_may(string project, string allowed)
    {
        var group = project is "Iris" or "Lily" ? "Apps" : "Lib";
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
