using System.Xml.Linq;

namespace Shopper.Tests;

/// <summary>The rules in AGENTS.md that a compiler does not check.</summary>
public sealed class LayoutTests
{
    private static readonly string Root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../.."));

    [Fact]
    public void No_source_file_is_longer_than_200_lines()
    {
        string[] skipped = ["bin", "obj", "node_modules", "wwwroot", "types"];
        var tooLong =
            from pattern in (string[])["*.cs", "*.ts", "*.tsx"]
            from folder in (string[])["src", "tests"]
            from file in Directory.EnumerateFiles(Path.Combine(Root, folder), pattern, SearchOption.AllDirectories)
            let path = Path.GetRelativePath(Root, file)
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
    [InlineData("Api", "Application Jobs")]
    [InlineData("Sync", "Contracts")]
    [InlineData("Desktop", "Domain Sync")]
    public void Projects_reference_only_what_they_may(string project, string allowed)
    {
        var file = Path.Combine(Root, $"src/Shopper.{project}/Shopper.{project}.csproj");
        var references = XDocument
            .Load(file)
            .Descendants("ProjectReference")
            .Select(r => Path.GetFileNameWithoutExtension(r.Attribute("Include")!.Value)["Shopper.".Length..]);
        Assert.Empty(references.Except(allowed.Split(' ')));
    }
}
