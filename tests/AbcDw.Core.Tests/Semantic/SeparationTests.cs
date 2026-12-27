using System.Text.RegularExpressions;
using Xunit;

namespace AbcDw.Core.Tests.Semantic;

/// <summary>
/// The semantic layer lives in the core, in a folder and a namespace of its own, and is
/// built on the rest of the core without the rest being built on it. Reports live beside
/// it the same way, and are built on the semantic layer without it being built on them.
/// Nothing but these tests holds that: a reference the other way would compile.
/// </summary>
/// <remarks>
/// One file is let to name the semantic layer and the reports: the list of every schema
/// and table AbcDw keeps, which names each registry so that setting a database up creates
/// them all. And reports name the semantic layer, since a report is made of its queries.
/// </remarks>
public sealed class SeparationTests
{
    /// <summary>What a file that refers to the semantic layer has in it: its namespace, in full or from inside <c>AbcDw</c>.</summary>
    private static readonly Regex RefersToIt = new(@"\bAbcDw\.Semantic\b|(?<![\w.])Semantic\.[A-Z]", RegexOptions.Compiled);

    /// <summary>What a file that refers to reports has in it: their namespace, in full or from inside <c>AbcDw</c>.</summary>
    private static readonly Regex RefersToReports = new(@"\bAbcDw\.Reporting\b|(?<![\w.])Reporting\.[A-Z]", RegexOptions.Compiled);

    [Fact]
    public void NothingInTheCoreTheEnginesOrTheAgentProvidersRefersToTheSemanticLayerButReports()
    {
        var files = SourceFilesOutside("Semantic", "Reporting");

        Assert.True(files.Length > 100, "The source files were not found where they are expected.");
        Assert.Empty(files.Where(file => RefersToIt.IsMatch(File.ReadAllText(file))).Select(Relative));
    }

    [Fact]
    public void NothingInTheCoreTheEnginesOrTheAgentProvidersRefersToReportsNotEvenTheSemanticLayer()
    {
        var files = SourceFilesOutside("Reporting");

        Assert.True(files.Length > 100, "The source files were not found where they are expected.");
        Assert.Contains(files, file => file.Contains(Path.Combine("AbcDw.Core", "Semantic"), StringComparison.OrdinalIgnoreCase));
        Assert.Empty(files.Where(file => RefersToReports.IsMatch(File.ReadAllText(file))).Select(Relative));
    }

    [Theory]
    [InlineData("Semantic", "namespace AbcDw.Semantic;")]
    [InlineData("Reporting", "namespace AbcDw.Reporting;")]
    public void EveryFileOfTheSemanticLayerAndOfReportsIsInItsNamespace(string folder, string declaration)
    {
        var ownFolder = Path.Combine(RepositoryRoot(), "src", "AbcDw.Core", folder);
        var files = Directory.EnumerateFiles(ownFolder, "*.cs", SearchOption.AllDirectories).ToArray();

        Assert.NotEmpty(files);
        Assert.Empty(files
            .Where(file => new FileInfo(file).Length > 0 && !File.ReadAllText(file).Contains(declaration, StringComparison.Ordinal))
            .Select(file => Path.GetRelativePath(ownFolder, file)));
    }

    /// <summary>
    /// The source files of the core, the engines, and the agent providers that are in none of
    /// the given folders of the core, but for the one file that lists every registry.
    /// </summary>
    private static string[] SourceFilesOutside(params string[] foldersOfTheCore)
    {
        var source = Path.Combine(RepositoryRoot(), "src");
        var own = foldersOfTheCore.Select(folder => Path.Combine(source, "AbcDw.Core", folder) + Path.DirectorySeparatorChar).ToArray();
        return new[] { "AbcDw.Core", "engines", "agents" }
            .SelectMany(folder => Directory.EnumerateFiles(Path.Combine(source, folder), "*.cs", SearchOption.AllDirectories))
            .Where(file => !own.Any(folder => file.StartsWith(folder, StringComparison.OrdinalIgnoreCase)) && !IsBuilt(file))
            .Where(file => !file.EndsWith(Path.Combine("AbcDw.Core", "Database", "AbcDwDatabase.cs"), StringComparison.OrdinalIgnoreCase))
            .ToArray();
    }

    private static string Relative(string file) => Path.GetRelativePath(Path.Combine(RepositoryRoot(), "src"), file);

    /// <summary>Whether a file is something a build left, not source.</summary>
    private static bool IsBuilt(string file) =>
        file.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(part => part is "bin" or "obj");

    /// <summary>The folder that holds the solution, found from the folder the tests run in.</summary>
    private static string RepositoryRoot()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
        {
            if (File.Exists(Path.Combine(folder.FullName, "AbcDw.slnx")))
            {
                return folder.FullName;
            }
        }

        throw new InvalidOperationException(
            "These tests read the source files of the solution, and no folder above the one they run in holds AbcDw.slnx.");
    }
}
