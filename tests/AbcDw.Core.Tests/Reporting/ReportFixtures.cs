using System.Text.Json.Nodes;
using AbcDw.Core.Tests.Semantic;
using AbcDw.Core.Tests.Semantic.Query;
using AbcDw.Reporting;
using AbcDw.Semantic;
using Xunit;

namespace AbcDw.Core.Tests.Reporting;

/// <summary>
/// The report kept as a file in the Fixtures folder beside this one, the model it is asked
/// of, and ways to make a report that differs from it in one thing. Nothing here reaches a
/// database.
/// </summary>
internal static class ReportFixtures
{
    /// <summary>
    /// The call report as text, with line ends as the documents write them and none at its
    /// end: a count of all calls, and a table of the calls by country, by state, and one by
    /// one.
    /// </summary>
    public static string CallPerformance { get; } = File
        .ReadAllText(Path.Combine(QueryFixtures.RepositoryRoot(), "tests", "AbcDw.Core.Tests", "Reporting", "Fixtures", "call-performance.report.json"))
        .Replace("\r\n", "\n")
        .TrimEnd('\n');

    /// <summary>The people and the calls, with what is said of all calls, and the hot leads.</summary>
    public static SemanticModel Calls { get; } = CallFixture.CallModel();

    /// <summary>The call report as text, after something of it was changed.</summary>
    public static string Changed(Action<JsonObject> change)
    {
        var report = JsonNode.Parse(CallPerformance)!.AsObject();
        change(report);
        return report.ToJsonString();
    }

    /// <summary>Reads a report that is expected to be one.</summary>
    public static ReportDefinition Parse(string json)
    {
        var read = ReportDocument.Read(json, out var errors);
        Assert.Empty(errors);
        return Assert.IsType<ReportDefinition>(read);
    }

    /// <summary>The call report, after something of it was changed.</summary>
    public static ReportDefinition Report(Action<JsonObject>? change = null) => Parse(change is null ? CallPerformance : Changed(change));

    /// <summary>The count of all calls, as the call report writes it.</summary>
    public static JsonNode Count(JsonObject report) => report["root"]!["children"]![0]!;

    /// <summary>The table of the calls, as the call report writes it.</summary>
    public static JsonNode Breakdown(JsonObject report) => report["root"]!["children"]![1]!;

    /// <summary>A column of a level of the table of the calls, both counted from 0.</summary>
    public static JsonNode Column(JsonObject report, int level, int column) => Breakdown(report)["levels"]![level]!["columns"]![column]!;

    /// <summary>The root node of a query of the call report, counted from 0: the count, then the calls by geography.</summary>
    public static JsonNode QueryRoot(JsonObject report, int query) => report["queries"]![query]!["query"]!["root"]!;
}
