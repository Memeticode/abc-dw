using System.Text.RegularExpressions;
using Xunit;

namespace AbcDw.Core.Tests.Semantic;

/// <summary>
/// The semantic layer lives in the core, in a folder and a namespace of its own, and is
/// built on the rest of the core without the rest being built on it. Nothing but this test
/// holds that: a reference the other way would compile.
/// </summary>
/// <remarks>
/// One file is let to name it: the list of every schema and table AbcDw keeps, which names
/// each registry so that setting a database up creates them all.
/// </remarks>
public sealed class SeparationTests
{
    /// <summary>What a file that refers to the semantic layer has in it: its namespace, in full or from inside <c>AbcDw</c>.</summary>
    private static readonly Regex RefersToIt = new(@"\bAbcDw\.Semantic\b|(?<![\w.])Semantic\.[A-Z]", RegexOptions.Compiled);

    [Fact]
    public void NothingInTheCoreTheEnginesOrTheAgentProvidersRefersToTheSemanticLayer()
    {
        var source = Path.Combine(RepositoryRoot(), "src");
        var ownFolder = Path.Combine(source, "AbcDw.Core", "Semantic") + Path.DirectorySeparatorChar;
        var files = new[] { "AbcDw.Core", "engines", "agents" }
            .SelectMany(folder => Directory.EnumerateFiles(Path.Combine(source, folder), "*.cs", SearchOption.AllDirectories))
            .Where(file => !file.StartsWith(ownFolder, StringComparison.OrdinalIgnoreCase) && !IsBuilt(file))
            .Where(file => !file.EndsWith(Path.Combine("AbcDw.Core", "Database", "AbcDwDatabase.cs"), StringComparison.OrdinalIgnoreCase))
            .ToArray();

        Assert.True(files.Length > 100, "The source files were not found where they are expected.");
        Assert.Empty(files.Where(file => RefersToIt.IsMatch(File.ReadAllText(file))).Select(file => Path.GetRelativePath(source, file)));
    }

    [Fact]
    public void EveryFileOfTheSemanticLayerIsInItsNamespace()
    {
        var ownFolder = Path.Combine(RepositoryRoot(), "src", "AbcDw.Core", "Semantic");
        var files = Directory.EnumerateFiles(ownFolder, "*.cs", SearchOption.AllDirectories).ToArray();

        Assert.NotEmpty(files);
        Assert.Empty(files
            .Where(file => new FileInfo(file).Length > 0 && !File.ReadAllText(file).Contains("namespace AbcDw.Semantic;", StringComparison.Ordinal))
            .Select(file => Path.GetRelativePath(ownFolder, file)));
    }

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
