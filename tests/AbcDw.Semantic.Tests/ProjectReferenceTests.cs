using System.Xml.Linq;
using Xunit;

namespace AbcDw.Semantic.Tests;

/// <summary>
/// What the semantic layer is built on, and what may be built on it, read from the project
/// files of the solution.
/// </summary>
/// <remarks>
/// The semantic layer refers to the core, so the compiler already keeps the core from
/// referring back. Nothing but these tests keeps an engine or an agent provider from it:
/// such a reference would compile.
/// </remarks>
public sealed class ProjectReferenceTests
{
    private const string Semantic = "AbcDw.Semantic";

    /// <summary>The projects that may refer to the semantic layer: those that offer it to users.</summary>
    private static readonly string[] MayReferToIt = ["AbcDw.Server", "AbcDw.Host"];

    [Fact]
    public void TheSemanticLayerRefersToTheCoreAndToNoOtherProject()
    {
        Assert.Equal(["AbcDw.Core"], SourceProjects()[Semantic]);
    }

    [Fact]
    public void NoProjectRefersToTheSemanticLayerButThoseThatOfferItToUsers()
    {
        var referring = SourceProjects()
            .Where(project => project.Value.Contains(Semantic))
            .Select(project => project.Key);

        Assert.Empty(referring.Except(MayReferToIt));
    }

    /// <summary>
    /// The projects of the solution under <c>src</c>, each by its name with the names of the
    /// projects it refers to.
    /// </summary>
    private static Dictionary<string, string[]> SourceProjects()
    {
        var root = RepositoryRoot();
        return XDocument.Load(Path.Combine(root, "AbcDw.slnx"))
            .Descendants("Project")
            .Select(project => project.Attribute("Path")!.Value.Replace('\\', '/'))
            .Where(path => path.StartsWith("src/", StringComparison.Ordinal))
            .ToDictionary(
                NameOf,
                path => XDocument.Load(Path.Combine(root, path))
                    .Descendants("ProjectReference")
                    .Select(reference => NameOf(reference.Attribute("Include")!.Value))
                    .Order(StringComparer.Ordinal)
                    .ToArray());
    }

    /// <summary>The name of a project, from the path of its file as a project or a solution writes it.</summary>
    private static string NameOf(string path) => Path.GetFileNameWithoutExtension(path.Replace('\\', '/'));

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
            "These tests read the project files of the solution, and no folder above the one they run in holds AbcDw.slnx.");
    }
}
