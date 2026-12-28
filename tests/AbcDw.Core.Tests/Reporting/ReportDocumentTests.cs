using System.Text.Json.Nodes;
using AbcDw.Core.Tests.Semantic.Query;
using AbcDw.Reporting;
using AbcDw.Semantic;
using Xunit;
using static AbcDw.Core.Tests.Reporting.ReportFixtures;

namespace AbcDw.Core.Tests.Reporting;

/// <summary>A report as JSON: what is written, what is read, and what is refused as it is read.</summary>
public sealed class ReportDocumentTests
{
    /// <summary>What is wrong with a text that is no report: the code and the path of each.</summary>
    private static (string Code, string Path)[] Faults(string json)
    {
        var report = ReportDocument.Read(json, out var errors);
        Assert.Null(report);
        Assert.NotEmpty(errors);
        return errors.Select(error => (error.Code, error.Path)).ToArray();
    }

    private static ReportError Fault(string json)
    {
        ReportDocument.Read(json, out var errors);
        return Assert.Single(errors);
    }

    // What is read and written

    [Fact]
    public void TheCallReportIsReadWithEverythingItSaysInTheOrderItSaysIt()
    {
        var report = Report();

        Assert.Equal(1, report.SchemaVersion);
        Assert.Equal("call-performance", report.Id);
        Assert.Equal("Call performance", report.Title);
        Assert.Equal(["overview", "geography"], report.Queries.Select(query => query.Id));

        var body = Assert.IsType<FlowElement>(report.Root);
        Assert.Equal("body", body.Id);
        Assert.Equal(["count", "breakdown"], body.Children.Select(child => child.Id));

        var count = Assert.IsType<MetricElement>(body.Children[0]);
        Assert.Equal(("Total calls", "overview", "summary", "calls", ReportFormat.Integer), (count.Title, count.Query, count.Node, count.Output, count.Format));

        var breakdown = Assert.IsType<TableElement>(body.Children[1]);
        Assert.Equal(("Calls by geography", "geography"), (breakdown.Title, breakdown.Query));
        Assert.Equal(["countries", "states", "calls"], breakdown.Levels.Select(level => level.Node));
        Assert.Equal(
            [("label", "State", null), ("calls", "Calls", ReportFormat.Integer), ("hot", "Hot leads", ReportFormat.Integer),
                ("hot-rate", "Hot rate", ReportFormat.Percent), ("share-of-parent", "Share of country", ReportFormat.Percent)],
            breakdown.Levels[1].Columns.Select(column => (column.Output, column.Label, column.Format)));
        Assert.Equal(
            [("call-id", "Call", null), ("person", "Person", null), ("status", "Status", (ReportFormat?)null)],
            breakdown.Levels[2].Columns.Select(column => (column.Output, column.Label, column.Format)));
    }

    [Fact]
    public void AReportIsWrittenTheSameWayEveryTime()
    {
        // The file is written as the writer writes: reading it and writing it gives the file.
        var written = ReportDocument.Write(Report());
        Assert.Equal(CallPerformance, written);
        Assert.Equal(written, ReportDocument.Write(Parse(written)));

        // However a report was written, once it is read and written it stays as it is.
        var loose = Changed(report =>
        {
            var count = Count(report).AsObject();
            var title = count["title"]!.DeepClone();
            count.Remove("title");
            count["title"] = title;
        });
        Assert.NotEqual(CallPerformance, loose);
        Assert.Equal(CallPerformance, ReportDocument.Write(Parse(loose)));
    }

    [Fact]
    public void AReportHoldsItsQueriesAsTheSemanticLayerWritesThemAndNothingOfARun()
    {
        var report = Report();
        var written = JsonNode.Parse(ReportDocument.Write(report))!.AsObject();

        // The query by geography is the one the semantic layer keeps as a fixture, so a change to how queries are written shows here.
        Assert.Equal(QueryFixtures.Read("calls-by-country.query.json"), SemanticQueryDocument.Write(report.Queries[1].Query));
        Assert.IsType<JsonObject>(written["queries"]![1]!["query"]);
        Assert.Equal(
            QueryFixtures.Read("calls-by-country.query.json"),
            SemanticQueryDocument.Write(QueryFixtures.Parse(written["queries"]![1]!["query"]!.ToJsonString())));

        // No state of a running report, nothing that was read, and nothing that narrows a query from outside.
        Assert.Equal(["schemaVersion", "id", "title", "queries", "root"], written.Select(said => said.Key));
        Assert.Equal(["id", "query"], written["queries"]![0]!.AsObject().Select(said => said.Key));
        Assert.Equal(["root"], written["queries"]![0]!["query"]!.AsObject().Select(said => said.Key));
    }

    [Fact]
    public void WhatIsNotSaidIsLeftOutAndListsKeepTheirOrder()
    {
        var report = new ReportDefinition
        {
            Id = "calls",
            Title = "Calls",
            Queries = Report().Queries,
            Root = new FlowElement
            {
                Id = "body",
                Children =
                [
                    new TableElement
                    {
                        Id = "countries",
                        Title = "By country",
                        Query = "geography",
                        Levels = [new() { Node = "countries", Columns = [new() { Output = "calls", Label = "Calls" }, new() { Output = "label", Label = "Country" }] }],
                    },
                    new MetricElement { Id = "count", Title = "Calls", Query = "overview", Node = "summary", Output = "calls" },
                ],
            },
        };

        var written = ReportDocument.Write(report);
        Assert.DoesNotContain("format", written, StringComparison.Ordinal);

        var read = Assert.IsType<FlowElement>(Parse(written).Root);
        Assert.Equal(["countries", "count"], read.Children.Select(child => child.Id));
        Assert.Equal(["calls", "label"], Assert.IsType<TableElement>(read.Children[0]).Levels[0].Columns.Select(column => column.Output));
        Assert.Null(Assert.IsType<MetricElement>(read.Children[1]).Format);
        Assert.Equal(written, ReportDocument.Write(Parse(written)));
    }

    // What is refused

    [Fact]
    public void ATextThatIsNoJsonOrNoObjectIsNoReport()
    {
        Assert.Equal([(ReportErrorCode.InvalidJson, "$")], Faults("{ \"id\": "));
        Assert.Equal([(ReportErrorCode.InvalidJson, "$")], Faults(CallPerformance + "}"));
        Assert.Equal([(ReportErrorCode.InvalidJson, "$")], Faults("// a report\n" + CallPerformance));
        Assert.Equal([(ReportErrorCode.InvalidValue, "$")], Faults("[]"));
        Assert.StartsWith("The text is no JSON.", Fault("{ \"id\": ").Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AReportOfAnotherVersionIsNotReadAtAll()
    {
        // Only the version is told of: what else such a report says cannot be judged by the rules of this version.
        var later = Changed(report =>
        {
            report["schemaVersion"] = 3;
            report["inputs"] = new JsonArray();
            Count(report)["kind"] = "gauge";
        });
        Assert.Equal([(ReportErrorCode.UnsupportedVersion, "$.schemaVersion")], Faults(later));
        Assert.Equal("The report is written in version 3 of the format. This code reads versions 1 to 2.", Fault(later).Message);
        Assert.Equal([(ReportErrorCode.UnsupportedVersion, "$.schemaVersion")], Faults(Changed(report => report["schemaVersion"] = 0)));

        Assert.Equal([(ReportErrorCode.MissingProperty, "$.schemaVersion")], Faults(Changed(report => report.Remove("schemaVersion"))));
        Assert.Equal([(ReportErrorCode.InvalidValue, "$.schemaVersion")], Faults(Changed(report => report["schemaVersion"] = "1")));
        Assert.Equal([(ReportErrorCode.InvalidValue, "$.schemaVersion")], Faults(Changed(report => report["schemaVersion"] = 1.5)));
    }

    [Fact]
    public void WhatHasToBeSaidCannotBeLeftOut()
    {
        Assert.Equal(
            [(ReportErrorCode.MissingProperty, "$.id"), (ReportErrorCode.MissingProperty, "$.title"), (ReportErrorCode.MissingProperty, "$.queries"),
                (ReportErrorCode.MissingProperty, "$.root")],
            Faults("""{ "schemaVersion": 1 }"""));
        Assert.Equal(
            [(ReportErrorCode.MissingProperty, "$.queries[0].id"), (ReportErrorCode.MissingProperty, "$.queries[1].query")],
            Faults(Changed(report =>
            {
                report["queries"]![0]!.AsObject().Remove("id");
                report["queries"]![1]!.AsObject().Remove("query");
            })));
        Assert.Equal(
            [(ReportErrorCode.MissingProperty, "$.root.id"), (ReportErrorCode.MissingProperty, "$.root.children")],
            Faults(Changed(report => report["root"] = new JsonObject { ["kind"] = "flow" })));
        Assert.Equal(
            [(ReportErrorCode.MissingProperty, "$.root.title"), (ReportErrorCode.MissingProperty, "$.root.query"), (ReportErrorCode.MissingProperty, "$.root.node"),
                (ReportErrorCode.MissingProperty, "$.root.output")],
            Faults(Changed(report => report["root"] = new JsonObject { ["id"] = "count", ["kind"] = "metric" })));
        Assert.Equal(
            [(ReportErrorCode.MissingProperty, "$.root.title"), (ReportErrorCode.MissingProperty, "$.root.query"), (ReportErrorCode.MissingProperty, "$.root.levels")],
            Faults(Changed(report => report["root"] = new JsonObject { ["id"] = "calls", ["kind"] = "table" })));
        Assert.Equal(
            [(ReportErrorCode.MissingProperty, "$.root.children[1].levels[0].node"), (ReportErrorCode.MissingProperty, "$.root.children[1].levels[1].columns"),
                (ReportErrorCode.MissingProperty, "$.root.children[1].levels[2].columns[0].output"),
                (ReportErrorCode.MissingProperty, "$.root.children[1].levels[2].columns[1].label")],
            Faults(Changed(report =>
            {
                Breakdown(report)["levels"]![0]!.AsObject().Remove("node");
                Breakdown(report)["levels"]![1]!.AsObject().Remove("columns");
                Column(report, 2, 0).AsObject().Remove("output");
                Column(report, 2, 1).AsObject().Remove("label");
            })));

        var untitled = Fault(Changed(report => Count(report).AsObject().Remove("title")));
        Assert.Equal(("count", "Element 'count' does not say its title."), (untitled.Element, untitled.Message));
    }

    [Fact]
    public void EachThingIsSaidAsTheKindOfJsonItIs()
    {
        Assert.Equal(
            [(ReportErrorCode.InvalidValue, "$.id"), (ReportErrorCode.InvalidValue, "$.title"), (ReportErrorCode.InvalidValue, "$.queries"),
                (ReportErrorCode.InvalidValue, "$.root")],
            Faults("""{ "schemaVersion": 1, "id": 7, "title": null, "queries": {}, "root": "body" }"""));
        Assert.Equal(
            [(ReportErrorCode.InvalidValue, "$.queries[0]"), (ReportErrorCode.InvalidValue, "$.root.children[0].title"),
                (ReportErrorCode.InvalidValue, "$.root.children[1].levels"), (ReportErrorCode.InvalidValue, "$.root.children[2]")],
            Faults(Changed(report =>
            {
                report["queries"]![0] = "overview";
                Count(report)["title"] = 10;
                Breakdown(report)["levels"] = "countries";
                report["root"]!["children"]!.AsArray().Add("more");
            })));
    }

    [Fact]
    public void NothingIsSaidTwice()
    {
        const string twice = """
            {
              "schemaVersion": 1, "id": "calls", "title": "Calls", "title": "All calls", "queries": [],
              "root": { "id": "count", "kind": "metric", "title": "Calls", "query": "overview", "node": "summary", "output": "calls", "output": "hot" }
            }
            """;
        Assert.Equal([(ReportErrorCode.DuplicateProperty, "$.title"), (ReportErrorCode.DuplicateProperty, "$.root.output")], Faults(twice));

        ReportDocument.Read(twice, out var errors);
        Assert.Equal("A report says 'title' more than once.", errors[0].Message);
        Assert.Equal(("count", "Element 'count' says 'output' more than once."), (errors[1].Element, errors[1].Message));
    }

    [Fact]
    public void AnElementSaysWhichOfTheThreeKindsItIs()
    {
        var unkind = Fault(Changed(report => Count(report).AsObject().Remove("kind")));
        Assert.Equal(
            (ReportErrorCode.MissingKind, "$.root.children[0].kind", "count", "Element 'count' does not say its kind: flow, metric, or table."),
            (unkind.Code, unkind.Path, unkind.Element, unkind.Message));

        // An element of a kind there is not is told of its kind alone, whatever else it says.
        var chart = Fault(Changed(report => Breakdown(report)["kind"] = "chart"));
        Assert.Equal(
            (ReportErrorCode.UnknownKind, "$.root.children[1].kind", "breakdown",
                "Element 'breakdown' says a kind there is not, \"chart\". An element is a flow, a metric, or a table."),
            (chart.Code, chart.Path, chart.Element, chart.Message));
        Assert.Equal([(ReportErrorCode.UnknownKind, "$.root.kind")], Faults(Changed(report => report["root"]!["kind"] = 3)));
        Assert.Equal([(ReportErrorCode.UnknownKind, "$.root.kind")], Faults(Changed(report => report["root"]!["kind"] = "Flow")));
    }

    [Fact]
    public void AnElementSaysOnlyWhatItsKindSaysAndNothingIsPassedOver()
    {
        Assert.Equal(
            [(ReportErrorCode.UnknownProperty, "$.root.title"), (ReportErrorCode.UnknownProperty, "$.root.direction"),
                (ReportErrorCode.UnknownProperty, "$.root.children[0].levels"), (ReportErrorCode.UnknownProperty, "$.root.children[1].output"),
                (ReportErrorCode.UnknownProperty, "$.root.children[1].children")],
            Faults(Changed(report =>
            {
                report["root"]!["title"] = "Calls";
                report["root"]!["direction"] = "horizontal";
                Count(report)["levels"] = new JsonArray();
                Breakdown(report)["output"] = "calls";
                Breakdown(report)["children"] = new JsonArray();
            })));
        Assert.Equal(
            [(ReportErrorCode.UnknownProperty, "$.state"), (ReportErrorCode.UnknownProperty, "$.queries[0].context"),
                (ReportErrorCode.UnknownProperty, "$.root.children[1].levels[0].page"), (ReportErrorCode.UnknownProperty, "$.root.children[1].levels[0].columns[0].width")],
            Faults(Changed(report =>
            {
                report["state"] = new JsonObject();
                report["queries"]![0]!["context"] = new JsonObject();
                Breakdown(report)["levels"]![0]!["page"] = 2;
                Column(report, 0, 0)["width"] = 120;
            })));

        Assert.Equal(
            "Element 'count' is a metric, and says 'levels', which only a table says. A metric says: id, kind, title, query, node, output, format.",
            Fault(Changed(report => Count(report)["levels"] = new JsonArray())).Message);
        Assert.Equal(
            "Element 'body' is a flow, and says 'title', which only a metric or a table says. A flow says: id, kind, children.",
            Fault(Changed(report => report["root"]!["title"] = "Calls")).Message);
        Assert.Equal(
            "Element 'body' does not say 'direction'. It says: id, kind, children.",
            Fault(Changed(report => report["root"]!["direction"] = "horizontal")).Message);
        Assert.Equal(
            "A column of element 'breakdown' does not say 'width'. It says: output, label, format.",
            Fault(Changed(report => Column(report, 0, 0)["width"] = 120)).Message);
    }

    [Fact]
    public void AFormatIsOneOfTheTwoThereAre()
    {
        var currency = Fault(Changed(report => Count(report)["format"] = "currency"));
        Assert.Equal(
            (ReportErrorCode.UnknownFormat, "$.root.children[0].format", "count",
                "Element 'count' says a format there is not, \"currency\". A format is integer, or percent. For neither, leave it out."),
            (currency.Code, currency.Path, currency.Element, currency.Message));
        Assert.Equal(
            [(ReportErrorCode.UnknownFormat, "$.root.children[1].levels[0].columns[1].format"), (ReportErrorCode.UnknownFormat, "$.root.children[1].levels[0].columns[3].format")],
            Faults(Changed(report =>
            {
                Column(report, 0, 1)["format"] = null;
                Column(report, 0, 3)["format"] = "Percent";
            })));
    }

    [Fact]
    public void AQueryOfAReportIsReadByTheSemanticLayerAndToldOfWhereItStandsInTheReport()
    {
        // What is wrong inside a query keeps the code the semantic layer gives it, with the path to the query before its own.
        ReportDocument.Read(
            Changed(report =>
            {
                QueryRoot(report, 0)["kind"] = "rows";
                QueryRoot(report, 1)["children"]![0]!["node"]!["limit"] = 10;
            }),
            out var errors);
        Assert.Equal(
            [(QueryErrorCode.UnknownKind, "$.queries[0].query.root.kind", "overview", "summary"),
                (QueryErrorCode.UnknownProperty, "$.queries[1].query.root.children[0].node.limit", "geography", "states")],
            errors.Select(error => (error.Code, error.Path, error.Query, error.Node)));
        Assert.Equal("Node 'summary' says a kind there is not, \"rows\". A node is of members, or aggregate.", errors[0].Message);
        Assert.All(errors, error => Assert.Null(error.Element));

        // A query stands in a report as an object, never as text that holds one.
        var asText = Changed(report => report["queries"]![0]!["query"] = report["queries"]![0]!["query"]!.ToJsonString());
        Assert.Equal([(QueryErrorCode.InvalidValue, "$.queries[0].query")], Faults(asText));
        Assert.Equal([(QueryErrorCode.MissingProperty, "$.queries[0].query.root")], Faults(Changed(report => report["queries"]![0]!["query"] = new JsonObject())));

        // And a report gives a query nothing that narrows it from outside.
        Assert.Equal(
            [(QueryErrorCode.UnknownProperty, "$.queries[0].query.context"), (QueryErrorCode.UnknownProperty, "$.queries[0].query.restrictions")],
            Faults(Changed(report =>
            {
                report["queries"]![0]!["query"]!["context"] = new JsonObject();
                report["queries"]![0]!["query"]!["restrictions"] = new JsonArray();
            })));
    }

    [Fact]
    public void EverythingThatIsWrongWithATextIsToldAtOnce()
    {
        Assert.Equal(
            [(ReportErrorCode.UnknownProperty, "$.owner"), (ReportErrorCode.InvalidValue, "$.title"), (QueryErrorCode.MissingScope, "$.queries[1].query.root.children[0].scope"),
                (ReportErrorCode.MissingProperty, "$.root.children[0].node"), (ReportErrorCode.UnknownFormat, "$.root.children[1].levels[2].columns[0].format")],
            Faults(Changed(report =>
            {
                report["owner"] = "someone";
                report["title"] = 2026;
                QueryRoot(report, 1)["children"]![0]!.AsObject().Remove("scope");
                Count(report).AsObject().Remove("node");
                Column(report, 2, 0)["format"] = "id";
            })));
    }
}
