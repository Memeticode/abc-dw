using System.Text.Json.Nodes;
using AbcDw.Core.Tests.Semantic;
using AbcDw.Reporting;
using AbcDw.Semantic;
using Xunit;
using static AbcDw.Core.Tests.Reporting.ReportFixtures;

namespace AbcDw.Core.Tests.Reporting;

/// <summary>
/// A report checked against a model: what its queries give, that each element shows an
/// output of a query, and everything that can be wrong with it. No data is read.
/// </summary>
public sealed class ReportDefinitionTests
{
    /// <summary>What is wrong with a report: the code, the path, and the element of each.</summary>
    private static (string Code, string Path, string? Element)[] Faults(ReportDefinition report, SemanticModel? model = null)
    {
        var description = report.Describe(model ?? Calls);
        Assert.False(description.IsValid);
        return description.Errors.Select(error => (error.Code, error.Path, error.Element)).ToArray();
    }

    private static (string Code, string Path, string? Element)[] Faults(Action<JsonObject> change) => Faults(Report(change));

    private static ReportError Fault(Action<JsonObject> change, SemanticModel? model = null) =>
        Assert.Single(Report(change).Describe(model ?? Calls).Errors);

    private static void Holds(ReportDefinition report, SemanticModel? model = null)
    {
        var description = report.Describe(model ?? Calls);
        Assert.Empty(description.Errors);
        Assert.True(description.IsValid);
    }

    private static JsonObject Level(string node, params (string Output, string Label)[] columns) => new()
    {
        ["node"] = node,
        ["columns"] = new JsonArray(columns.Select(column => (JsonNode)new JsonObject { ["output"] = column.Output, ["label"] = column.Label }).ToArray()),
    };

    /// <summary>The calls with something more said of all of them.</summary>
    private static SemanticModel CallsWith(params PopulationAttributeField[] more) => CallFixture.CallModel(
        new UniversalPopulation
        {
            Name = CallFixture.OfAllCalls.Name,
            SegmentFields = CallFixture.OfAllCalls.SegmentFields,
            AttributeFields = [.. CallFixture.OfAllCalls.AttributeFields, .. more],
        },
        CallFixture.HotLeads());

    // A report that holds

    [Fact]
    public void TheCallReportHoldsAndEveryValueItShowsIsAnOutputOfAQuery()
    {
        var report = Report();
        var description = report.Describe(Calls);

        Assert.True(description.IsValid);
        Assert.Empty(description.Errors);
        Assert.Equal(["overview", "geography"], description.Queries.Select(query => query.Id));
        Assert.All(description.Queries, query => Assert.True(query.Description.IsValid));

        // The count is the one row of a node that tells nothing apart.
        var summary = description.Queries[0].Description.Root!;
        Assert.Equal(("summary", QueryRows.One), (summary.Id, summary.Rows));
        Assert.Equal(ValueKind.Integer, Assert.Single(summary.Columns, column => column.Id == "calls").Kind);

        // Each level of the table is a node of the other query, each below the one before, and each column a column of that node.
        var table = Assert.IsType<TableElement>(Assert.IsType<FlowElement>(report.Root).Children[1]);
        var node = description.Queries[1].Description.Root!;
        foreach (var level in table.Levels)
        {
            Assert.Equal(level.Node, node.Id);
            Assert.All(level.Columns, column => Assert.Contains(node.Columns, shown => shown.Id == column.Output));
            node = node.Children.FirstOrDefault()?.Node!;
        }

        // What can be nothing can be shown: the person and the status of a call may be empty, and a rate undefined.
        var calls = description.Queries[1].Description.Root!.Children[0].Node.Children[0].Node;
        Assert.Equal([("call-id", false), ("person", true), ("status", true)], calls.Columns.Select(column => (column.Id, column.Nullable)));
    }

    [Fact]
    public void WhatIsShownCanChangeWithoutWhatIsAskedChanging()
    {
        var asked = ReportDocument.Write(Report());
        string Queries(ReportDefinition report) => JsonNode.Parse(ReportDocument.Write(report))!["queries"]!.ToJsonString();

        // A caption changes, the elements change places, and a column moves: every binding still holds, and the queries are as they were.
        var changed = Report(report =>
        {
            Count(report)["title"] = "Calls made";
            Column(report, 1, 4)["label"] = "Of the country";
            var columns = Breakdown(report)["levels"]![0]!["columns"]!.AsArray();
            var first = columns[0]!;
            columns.RemoveAt(0);
            columns.Add(first);
            var children = report["root"]!["children"]!.AsArray();
            var count = children[0]!;
            children.RemoveAt(0);
            children.Add(count);
        });
        Holds(changed);
        Assert.Equal(Queries(Parse(asked)), Queries(changed));
        Assert.Equal(["breakdown", "count"], Assert.IsType<FlowElement>(changed.Root).Children.Select(child => child.Id));

        // Two elements show the same query, each in its own way.
        Holds(Report(report => report["root"]!["children"]!.AsArray().Add(new JsonObject
        {
            ["id"] = "countries",
            ["kind"] = "table",
            ["title"] = "Countries",
            ["query"] = "geography",
            ["levels"] = new JsonArray(Level("countries", ("label", "Country"), ("hot-rate", "Rate"))),
        })));
    }

    [Fact]
    public void AReportIsATreeOfElementsWithOneRootOfAnyKind()
    {
        // A flow in a flow.
        Holds(Report(report =>
        {
            var table = Breakdown(report).DeepClone();
            report["root"]!["children"]!.AsArray().RemoveAt(1);
            report["root"]!["children"]!.AsArray().Add(new JsonObject { ["id"] = "details", ["kind"] = "flow", ["children"] = new JsonArray(table) });
        }));

        // A metric alone, and a table alone.
        Holds(Report(report => report["root"] = Count(report).DeepClone()));
        Holds(Report(report => report["root"] = Breakdown(report).DeepClone()));

        // A query that no element shows is still described, and is no fault.
        var description = Report(report => report["root"] = Count(report).DeepClone()).Describe(Calls);
        Assert.Equal(["overview", "geography"], description.Queries.Select(query => query.Id));
    }

    [Fact]
    public void ATableFollowsOneWayDownItsQueryAndMayStopBeforeItEnds()
    {
        Holds(Report(report => Breakdown(report)["levels"]!.AsArray().RemoveAt(2)));
        Holds(Report(report =>
        {
            Breakdown(report)["levels"]!.AsArray().RemoveAt(2);
            Breakdown(report)["levels"]!.AsArray().RemoveAt(1);
        }));

        // The same output ID in two nodes is two outputs: each level shows its own.
        var report = Report();
        var levels = Assert.IsType<TableElement>(Assert.IsType<FlowElement>(report.Root).Children[1]).Levels;
        Assert.Contains(levels[0].Columns, column => column.Output == "calls");
        Assert.Contains(levels[1].Columns, column => column.Output == "calls");
    }

    // IDs, titles, and labels

    [Fact]
    public void ReportsQueriesAndElementsAreNamedAsTheSemanticLayerNamesThings()
    {
        // A query that is named wrongly is still found by the element that names it so: only the name is told of.
        Assert.Equal(
            [(ReportErrorCode.InvalidId, "$.id", null), (ReportErrorCode.InvalidId, "$.queries[0].id", null),
                (ReportErrorCode.InvalidId, "$.root.children[0].id", "Total Calls")],
            Faults(report =>
            {
                report["id"] = "Call Performance";
                report["queries"]![0]!["id"] = "over view";
                Count(report)["query"] = "over view";
                Count(report)["id"] = "Total Calls";
            }));

        Assert.Equal(
            "'Call Performance' cannot be the ID of a report. An ID is 1 to 100 characters, starts with a lower-case letter or underscore, " +
            "and contains only lower-case ASCII letters, digits, underscores, and hyphens.",
            Fault(report => report["id"] = "Call Performance").Message);
        Assert.Equal([(ReportErrorCode.InvalidId, "$.root.id", "")], Faults(report => report["root"]!["id"] = ""));
        Assert.Equal([(ReportErrorCode.InvalidId, "$.root.id", " body")], Faults(report => report["root"]!["id"] = " body"));
        Assert.Equal([(ReportErrorCode.InvalidId, "$.root.children[1].id", "x".PadRight(101, 'x'))], Faults(report => Breakdown(report)["id"] = "x".PadRight(101, 'x')));
    }

    [Fact]
    public void QueriesAndElementsAreNamedApartAndEachAmongItsOwnOnlyOnce()
    {
        // An element and a query may have the same ID, and so may the report.
        Holds(Report(report =>
        {
            report["id"] = "overview";
            Count(report)["id"] = "overview";
            Breakdown(report)["id"] = "geography";
        }));

        // Two elements with one ID are read, and told of when the report is described, however deep either is.
        var twice = Faults(report =>
        {
            Breakdown(report)["id"] = "body";
        });
        Assert.Equal([(ReportErrorCode.DuplicateElementId, "$.root.children[1].id", "body")], twice);
        Assert.Equal(
            "Two elements of the report have the ID 'body'. An element is told from every other by its ID, however deep either is.",
            Fault(report => Breakdown(report)["id"] = "body").Message);

        // Of two queries with one ID an element finds the first, and the second is told of.
        var again = Fault(report =>
        {
            var overview = report["queries"]![0]!.DeepClone();
            report["queries"]!.AsArray().Add(overview);
        });
        Assert.Equal(
            (ReportErrorCode.DuplicateQueryId, "$.queries[2].id", "overview",
                "Two queries of the report have the ID 'overview'. An element names a query by its ID, so each query has its own."),
            (again.Code, again.Path, again.Query, again.Message));
    }

    [Fact]
    public void AReportAMetricATableAndAColumnSayWhatTheyAreCalled()
    {
        Assert.Equal(
            [(ReportErrorCode.MissingTitle, "$.title", null), (ReportErrorCode.MissingTitle, "$.root.children[0].title", "count"),
                (ReportErrorCode.MissingTitle, "$.root.children[1].title", "breakdown"),
                (ReportErrorCode.MissingLabel, "$.root.children[1].levels[0].columns[0].label", "breakdown"),
                (ReportErrorCode.MissingLabel, "$.root.children[1].levels[2].columns[1].label", "breakdown")],
            Faults(report =>
            {
                report["title"] = "";
                Count(report)["title"] = "   ";
                Breakdown(report)["title"] = "\t";
                Column(report, 0, 0)["label"] = "";
                Column(report, 2, 1)["label"] = " ";
            }));

        Assert.Equal("Metric 'count' has no title. A title cannot be left out or blank.", Fault(report => Count(report)["title"] = "").Message);
        Assert.Equal(
            "The column of output 'label' in level 1 of table 'breakdown' has no label. A label cannot be left out or blank.",
            Fault(report => Column(report, 0, 0)["label"] = "").Message);

        // A title and a label follow the rule of a name in the semantic layer: at most 200 characters, on one line.
        var most = new string('a', 200);
        Holds(Report(report =>
        {
            report["title"] = most;
            Count(report)["title"] = most;
            Breakdown(report)["title"] = most;
            Column(report, 0, 0)["label"] = most;
        }));
        Assert.Equal(
            [(ReportErrorCode.InvalidTitle, "$.title", null), (ReportErrorCode.InvalidTitle, "$.root.children[0].title", "count"),
                (ReportErrorCode.InvalidTitle, "$.root.children[1].title", "breakdown"),
                (ReportErrorCode.InvalidLabel, "$.root.children[1].levels[0].columns[0].label", "breakdown"),
                (ReportErrorCode.InvalidLabel, "$.root.children[1].levels[1].columns[4].label", "breakdown")],
            Faults(report =>
            {
                report["title"] = most + "a";
                Count(report)["title"] = "Total\ncalls";
                Breakdown(report)["title"] = "Calls\tby geography";
                Column(report, 0, 0)["label"] = most + "a";
                Column(report, 1, 4)["label"] = "Share of\r\ncountry";
            }));
        Assert.Equal("The title of the report has 201 characters. The most allowed is 200.", Fault(report => report["title"] = most + "a").Message);
        Assert.Equal(
            "The title of metric 'count' holds a line break or another character that cannot be shown. A title is on one line.",
            Fault(report => Count(report)["title"] = "Total\ncalls").Message);
        Assert.Equal(
            "The label of the column of output 'label' in level 1 of table 'breakdown' has 201 characters. The most allowed is 200.",
            Fault(report => Column(report, 0, 0)["label"] = most + "a").Message);

        // A label is told of also when the query of its table is not found.
        Assert.Equal(
            [(ReportErrorCode.UnknownQuery, "$.root.children[1].query", "breakdown"),
                (ReportErrorCode.MissingLabel, "$.root.children[1].levels[0].columns[0].label", "breakdown")],
            Faults(report =>
            {
                Breakdown(report)["query"] = "regions";
                Column(report, 0, 0)["label"] = "";
            }));
    }

    // What an element names

    [Fact]
    public void AnElementThatNamesAQueryTheReportDoesNotHaveIsToldOfThatAlone()
    {
        // Thirteen columns hang on the query, and none of them is told of.
        var missing = Fault(report => Breakdown(report)["query"] = "regions");
        Assert.Equal(
            (ReportErrorCode.UnknownQuery, "$.root.children[1].query", "breakdown", "regions",
                "Table 'breakdown' names query 'regions', which the report does not have. It has: overview, geography."),
            (missing.Code, missing.Path, missing.Element, missing.Query, missing.Message));

        // References are exact: another case is another name.
        Assert.Equal([(ReportErrorCode.UnknownQuery, "$.root.children[0].query", "count")], Faults(report => Count(report)["query"] = "Overview"));
        Assert.Equal(
            [(ReportErrorCode.UnknownQuery, "$.root.children[0].query", "count"), (ReportErrorCode.UnknownQuery, "$.root.children[1].query", "breakdown")],
            Faults(report => report["queries"] = new JsonArray()));
    }

    [Fact]
    public void AnElementNamesANodeOfItsOwnQuery()
    {
        var unknown = Fault(report => Breakdown(report)["levels"]![1]!["node"] = "regions");
        Assert.Equal(
            (ReportErrorCode.UnknownNode, "$.root.children[1].levels[1].node", "breakdown", "geography", "regions",
                "Table 'breakdown' names node 'regions', which query 'geography' does not have. It has: countries, states, calls."),
            (unknown.Code, unknown.Path, unknown.Element, unknown.Query, unknown.Node, unknown.Message));

        // A node of another query of the report is no node of this one, and what hangs on it is passed over.
        Assert.Equal([(ReportErrorCode.UnknownNode, "$.root.children[0].node", "count")], Faults(report => Count(report)["node"] = "countries"));
        Assert.Equal([(ReportErrorCode.UnknownNode, "$.root.children[0].node", "count")], Faults(report => Count(report)["node"] = "Summary"));
    }

    [Fact]
    public void AnOutputThatItsNodeDoesNotShowIsToldOfByElementLevelAndColumn()
    {
        // The hot rate is worked out of many calls, and one call has none.
        var missing = Fault(report => Column(report, 2, 2)["output"] = "hot-rate");
        Assert.Equal(
            (ReportErrorCode.UnknownOutput, "$.root.children[1].levels[2].columns[2].output", "breakdown", "geography", "calls",
                "Table 'breakdown' shows output 'hot-rate' of node 'calls', which that node of query 'geography' does not show. " +
                "It shows: call-id, person, status."),
            (missing.Code, missing.Path, missing.Element, missing.Query, missing.Node, missing.Message));

        Assert.Equal([(ReportErrorCode.UnknownOutput, "$.root.children[0].output", "count")], Faults(report => Count(report)["output"] = "hot"));
        Assert.Equal([(ReportErrorCode.UnknownOutput, "$.root.children[1].levels[0].columns[1].output", "breakdown")], Faults(report => Column(report, 0, 1)["output"] = "Calls"));

        // What tells a call from another is its key, and the key is an output only where the query asks to show it.
        Assert.Equal(
            [(ReportErrorCode.UnknownOutput, "$.root.children[1].levels[2].columns[0].output", "breakdown")],
            Faults(report => Column(report, 2, 0)["output"] = "id"));
        Assert.Equal(
            [(ReportErrorCode.UnknownOutput, "$.root.children[1].levels[2].columns[0].output", "breakdown")],
            Faults(report => QueryRoot(report, 1)["children"]![0]!["node"]!["children"]![0]!["node"]!["fields"]!.AsArray().RemoveAt(0)));
    }

    [Fact]
    public void AFlowATableAndALevelHoldSomething()
    {
        Assert.Equal([(ReportErrorCode.NoChildren, "$.root.children", "body")], Faults(report => report["root"]!["children"] = new JsonArray()));
        Assert.Equal([(ReportErrorCode.NoLevels, "$.root.children[1].levels", "breakdown")], Faults(report => Breakdown(report)["levels"] = new JsonArray()));
        Assert.Equal(
            [(ReportErrorCode.NoColumns, "$.root.children[1].levels[1].columns", "breakdown")],
            Faults(report => Breakdown(report)["levels"]![1]!["columns"] = new JsonArray()));
        Assert.Equal(
            [(ReportErrorCode.DuplicateColumn, "$.root.children[1].levels[0].columns[3].output", "breakdown")],
            Faults(report => Column(report, 0, 3)["output"] = "calls"));

        Assert.Equal("Flow 'body' holds no element. A flow holds at least one.", Fault(report => report["root"]!["children"] = new JsonArray()).Message);
        Assert.Equal(
            "Level 1 of table 'breakdown' shows output 'calls' more than once. A level shows an output in one column.",
            Fault(report => Column(report, 0, 3)["output"] = "calls").Message);
    }

    [Fact]
    public void ATableStartsFromTheRootAndEachLevelIsAChildOfTheOneBefore()
    {
        // A level is skipped.
        var skipped = Fault(report => Breakdown(report)["levels"]!.AsArray().RemoveAt(1));
        Assert.Equal(
            (ReportErrorCode.LevelNotBelowPrevious, "$.root.children[1].levels[1].node", "breakdown", "calls",
                "Level 2 of table 'breakdown' shows node 'calls', which is no child of node 'countries', the node of the level before. " +
                "Node 'calls' is a child of node 'states'."),
            (skipped.Code, skipped.Path, skipped.Element, skipped.Node, skipped.Message));

        // The table starts below the root.
        var below = Fault(report => Breakdown(report)["levels"]!.AsArray().RemoveAt(0));
        Assert.Equal(
            (ReportErrorCode.NodeNotRoot, "$.root.children[1].levels[0].node", "breakdown",
                "The first level of table 'breakdown' shows node 'states', which is not the root of query 'geography'. A table starts from " +
                "the root, 'countries', and each level after it shows a child of the level before."),
            (below.Code, below.Path, below.Element, below.Message));

        // The levels are the wrong way round: each is told of, with its columns still found in its own node.
        Assert.Equal(
            [(ReportErrorCode.NodeNotRoot, "$.root.children[1].levels[0].node", "breakdown"),
                (ReportErrorCode.LevelNotBelowPrevious, "$.root.children[1].levels[1].node", "breakdown"),
                (ReportErrorCode.LevelNotBelowPrevious, "$.root.children[1].levels[2].node", "breakdown")],
            Faults(report =>
            {
                var levels = Breakdown(report)["levels"]!.AsArray();
                var (countries, states, calls) = (levels[0]!.DeepClone(), levels[1]!.DeepClone(), levels[2]!.DeepClone());
                Breakdown(report)["levels"] = new JsonArray(calls, states, countries);
            }));

        // The same level twice.
        Assert.Equal(
            [(ReportErrorCode.LevelNotBelowPrevious, "$.root.children[1].levels[1].node", "breakdown"),
                (ReportErrorCode.LevelNotBelowPrevious, "$.root.children[1].levels[2].node", "breakdown")],
            Faults(report => Breakdown(report)["levels"]![1] = Breakdown(report)["levels"]![0]!.DeepClone()));

        // A level after one whose node is not found is not checked against it.
        Assert.Equal(
            [(ReportErrorCode.UnknownNode, "$.root.children[1].levels[1].node", "breakdown")],
            Faults(report => Breakdown(report)["levels"]![1] = Level("regions", ("label", "Region"))));
    }

    // What a metric shows

    [Fact]
    public void AMetricShowsOneNumberOfTheRootOfItsQuery()
    {
        // A node that gives a row for each country gives no one number.
        var grouped = Fault(report =>
        {
            Count(report)["query"] = "geography";
            Count(report)["node"] = "countries";
        });
        Assert.Equal(
            (ReportErrorCode.MetricOfManyRows, "$.root.children[0].node", "count", "countries",
                "Metric 'count' shows node 'countries' of query 'geography', which gives a row for each combination of its segments. " +
                "A metric shows one number: ask it of an aggregate node with no segments."),
            (grouped.Code, grouped.Path, grouped.Element, grouped.Node, grouped.Message));

        // A node below the root is asked again for each row above it, and a metric is under no row.
        var under = Fault(report =>
        {
            Count(report)["query"] = "geography";
            Count(report)["node"] = "states";
        });
        Assert.Equal(
            (ReportErrorCode.NodeNotRoot, "$.root.children[0].node", "count",
                "Metric 'count' shows node 'states', which is not the root of query 'geography': a row of it is under a row of node 'countries', " +
                "and a metric is under none. A metric shows a number of the root, 'countries'."),
            (under.Code, under.Path, under.Element, under.Message));

        // The members of a population are a row each.
        var members = Fault(report =>
        {
            QueryRoot(report, 0).AsObject().Remove("attributes");
            QueryRoot(report, 0)["kind"] = "members";
            QueryRoot(report, 0)["fields"] = new JsonArray(new JsonObject { ["id"] = "calls", ["path"] = "id" });
        });
        Assert.Equal(ReportErrorCode.MetricOfManyRows, members.Code);
        Assert.Contains("gives a row for each member", members.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AMetricShowsAnIntegerOrANumber()
    {
        // A number that can be nothing is still a number.
        Holds(Report(report =>
        {
            QueryRoot(report, 0)["attributes"]!.AsArray().Add(new JsonObject { ["id"] = "duration", ["attribute"] = "average-duration" });
            Count(report)["output"] = "duration";
            Count(report).AsObject().Remove("format");
        }));

        var day = Fault(
            report =>
            {
                QueryRoot(report, 0)["attributes"]!.AsArray().Add(new JsonObject { ["id"] = "day", ["attribute"] = "busiest-day" });
                Count(report)["output"] = "day";
            },
            CallsWith(new PopulationAttributeField { Id = "busiest-day", Kind = ValueKind.Date }));
        Assert.Equal(
            (ReportErrorCode.MetricNotNumeric, "$.root.children[0].output", "count",
                "Metric 'count' shows output 'day' of node 'summary', which is Date. A metric shows an integer or a number."),
            (day.Code, day.Path, day.Element, day.Message));
    }

    // Formats and kinds of value

    [Fact]
    public void AFormatIsForTheKindOfValueItIsAskedOf()
    {
        // An integer as a percentage is for a count that is a share already. A number as a percentage needs nothing said.
        Holds(Report(report =>
        {
            Count(report)["format"] = "percent";
            Column(report, 0, 1)["format"] = "percent";
            Column(report, 0, 3).AsObject().Remove("format");
        }));

        var text = Fault(report => Column(report, 0, 0)["format"] = "percent");
        Assert.Equal(
            (ReportErrorCode.IncompatibleFormat, "$.root.children[1].levels[0].columns[0].format", "breakdown", "countries",
                "Table 'breakdown' shows output 'label' of node 'countries' as a percentage, and it is Text. A percentage is shown of a number or an integer."),
            (text.Code, text.Path, text.Element, text.Node, text.Message));

        var rate = Fault(report => Column(report, 1, 3)["format"] = "integer");
        Assert.Equal(
            (ReportErrorCode.IncompatibleFormat, "$.root.children[1].levels[1].columns[3].format",
                "Table 'breakdown' shows output 'hot-rate' of node 'states' as an integer, and it is Number. An integer is shown of an integer."),
            (rate.Code, rate.Path, rate.Message));

        Assert.Equal(
            [(ReportErrorCode.IncompatibleFormat, "$.root.children[0].format", "count"),
                (ReportErrorCode.IncompatibleFormat, "$.root.children[1].levels[2].columns[2].format", "breakdown")],
            Faults(report =>
            {
                QueryRoot(report, 0)["attributes"]!.AsArray().Add(new JsonObject { ["id"] = "duration", ["attribute"] = "average-duration" });
                Count(report)["output"] = "duration";
                Column(report, 2, 2)["format"] = "integer";
            }));
    }

    [Fact]
    public void AnElementShowsOneValueNotAThingAndNotAList()
    {
        // The person of a call is a thing of another entity. Its name is a value.
        var person = Fault(report =>
        {
            QueryRoot(report, 1)["children"]![0]!["node"]!["children"]![0]!["node"]!["fields"]!.AsArray()
                .Add(new JsonObject { ["id"] = "who", ["path"] = "person" });
            Column(report, 2, 1)["output"] = "who";
        });
        Assert.Equal(
            (ReportErrorCode.EntityOutput, "$.root.children[1].levels[2].columns[1].output", "breakdown", "calls",
                "Table 'breakdown' shows output 'who' of node 'calls', which is a thing of entity 'person' and not a value. " +
                "Ask the query for one of its fields, and show that."),
            (person.Code, person.Path, person.Element, person.Node, person.Message));

        // Something said of all calls that is a list is an output of the query, and no element shows it: not a metric, not a column.
        var heard = CallsWith(new PopulationAttributeField { Id = "topics-heard", Kind = ValueKind.Text, Forms = [ValueForm.List] });
        void AskForTopics(JsonObject report)
        {
            QueryRoot(report, 0)["attributes"]!.AsArray().Add(new JsonObject { ["id"] = "topics", ["attribute"] = "topics-heard" });
            QueryRoot(report, 1)["attributes"]!.AsArray().Add(new JsonObject { ["id"] = "topics", ["attribute"] = "topics-heard" });
        }

        Holds(Report(AskForTopics), heard);
        var listed = Report(report =>
        {
            AskForTopics(report);
            Count(report)["output"] = "topics";
            Count(report).AsObject().Remove("format");
            Column(report, 0, 2)["output"] = "topics";
        }).Describe(heard).Errors;
        Assert.Equal(
            [(ReportErrorCode.MultiValuedOutput, "$.root.children[0].output", "count"),
                (ReportErrorCode.MultiValuedOutput, "$.root.children[1].levels[0].columns[2].output", "breakdown")],
            listed.Select(error => (error.Code, error.Path, error.Element)));
        Assert.Equal(
            "Metric 'count' shows output 'topics' of node 'summary', which holds List of Text for each row. An element shows one value.",
            listed[0].Message);

        // A field of a call that is a list is refused by the query itself, and told of where the query stands in the report.
        var topics = Fault(report =>
            QueryRoot(report, 1)["children"]![0]!["node"]!["children"]![0]!["node"]!["fields"]!.AsArray()
                .Add(new JsonObject { ["id"] = "topics", ["path"] = "topics" }));
        Assert.Equal(
            (QueryErrorCode.MultiValuedField, "$.queries[1].query.root.children[0].node.children[0].node.fields[3].path", null, "geography", "calls"),
            (topics.Code, topics.Path, topics.Element, topics.Query, topics.Node));
    }

    // The model changes under a report

    [Fact]
    public void AReportWhoseModelChangedIsStillReadAndToldWhatItNoLongerFinds()
    {
        // The count of calls is renamed in the model. The report as it is kept names the old one.
        var renamed = CallFixture.CallModel(
            new UniversalPopulation
            {
                Name = CallFixture.OfAllCalls.Name,
                SegmentFields = CallFixture.OfAllCalls.SegmentFields,
                AttributeFields = [new() { Id = "calls-made", Kind = ValueKind.Integer, Expression = CallFixture.Apply("count") }],
            },
            CallFixture.HotLeads());

        var report = Report();
        var description = report.Describe(renamed);

        Assert.False(description.IsValid);
        Assert.All(description.Errors, error => Assert.Equal(QueryErrorCode.UnknownAttribute, error.Code));
        Assert.All(description.Errors, error => Assert.Null(error.Element));
        var first = description.Errors[0];
        Assert.Equal(("$.queries[0].query.root.attributes[0].attribute", "overview", "summary"), (first.Path, first.Query, first.Node));
        Assert.Contains("'total-calls'", first.Message, StringComparison.Ordinal);
        Assert.Contains(description.Errors, error => error is { Path: "$.queries[1].query.root.attributes[0].attribute", Query: "geography", Node: "countries" });

        // Both queries are told of, each described though wrong, and no element is told of what it can no longer be checked against.
        Assert.Equal(["overview", "geography"], description.Queries.Select(query => query.Id));
        Assert.All(description.Queries, query => Assert.False(query.Description.IsValid));

        // The model as it was still takes the report, and so does the changed one once the report names the new attribute.
        Holds(report);
        Holds(Parse(CallPerformance.Replace("\"total-calls\"", "\"calls-made\"", StringComparison.Ordinal)), renamed);

        // A segment that is gone breaks the one query that asks for it, and leaves the other and its metric alone.
        var withoutStates = CallFixture.CallModel(
            new UniversalPopulation
            {
                Name = CallFixture.OfAllCalls.Name,
                SegmentFields = [CallFixture.OfAllCalls.SegmentFields[0]],
                AttributeFields = CallFixture.OfAllCalls.AttributeFields,
            },
            CallFixture.HotLeads());
        var gone = Assert.Single(report.Describe(withoutStates).Errors);
        Assert.Equal(
            (QueryErrorCode.UnknownSegment, "$.queries[1].query.root.children[0].node.segments[0].segment", "geography", "states"),
            (gone.Code, gone.Path, gone.Query, gone.Node));
    }

    // Several things wrong

    [Fact]
    public void ThingsThatAreWrongApartAreEachToldOfInTheOrderOfTheReport()
    {
        Assert.Equal(
            [(ReportErrorCode.UnknownOutput, "$.root.children[0].output", "count"),
                (ReportErrorCode.UnknownOutput, "$.root.children[1].levels[2].columns[2].output", "breakdown")],
            Faults(report =>
            {
                Count(report)["output"] = "cals";
                Column(report, 2, 2)["output"] = "hot-rate";
            }));

        // What is wrong in a query comes before what is wrong in an element, whichever was written first.
        Assert.Equal(
            [(QueryErrorCode.UnknownSegment, "$.queries[1].query.root.segments[0].segment", null), (ReportErrorCode.MissingTitle, "$.root.children[0].title", "count"),
                (ReportErrorCode.NoLevels, "$.root.children[1].levels", "breakdown")],
            Faults(report =>
            {
                QueryRoot(report, 1)["segments"]![0]!["segment"] = "continent";
                Count(report)["title"] = "";
                Breakdown(report)["levels"] = new JsonArray();
            }));
    }

    // A report made in code

    [Fact]
    public void AReportMadeInCodeIsCheckedAsOneThatWasRead()
    {
        var queries = Report().Queries;
        var count = new MetricElement { Id = "count", Title = "Calls", Query = "overview", Node = "summary", Output = "calls", Format = ReportFormat.Integer };
        ReportDefinition With(ReportElement root, int version = 1) => new() { SchemaVersion = version, Id = "calls", Title = "Calls", Queries = queries, Root = root };

        Holds(With(count));
        Holds(With(new FlowElement { Id = "body", Children = [count] }));

        // A report of another version is told of its version alone, as when one is read: nothing else it says is judged, and no query is described.
        Assert.Equal([(ReportErrorCode.UnsupportedVersion, "$.schemaVersion", null)], Faults(With(count, version: 3)));
        var later = new ReportDefinition
        {
            SchemaVersion = 3,
            Id = "Not An ID",
            Title = "",
            Queries = [.. queries, queries[0], null!],
            Root = new FlowElement
            {
                Id = "body",
                Children = [new MetricElement { Id = "body", Title = "Calls\nmade", Query = "nowhere", Node = "summary", Output = "calls" }, null!],
            },
        };
        var described = later.Describe(Calls);
        Assert.Equal(
            [(ReportErrorCode.UnsupportedVersion, "$.schemaVersion", "The report is written in version 3 of the format. This code reads versions 1 to 2.")],
            described.Errors.Select(error => (error.Code, error.Path, error.Message)));
        Assert.Empty(described.Queries);
        Assert.False(described.IsValid);

        // The same report in this version is told of each of those things.
        Assert.Equal(
            [ReportErrorCode.InvalidId, ReportErrorCode.MissingTitle, ReportErrorCode.DuplicateQueryId, ReportErrorCode.MissingProperty,
                ReportErrorCode.DuplicateElementId, ReportErrorCode.InvalidTitle, ReportErrorCode.UnknownQuery, ReportErrorCode.MissingProperty],
            new ReportDefinition { Id = later.Id, Title = later.Title, Queries = later.Queries, Root = later.Root }
                .Describe(Calls).Errors.Select(error => error.Code));

        // The same element in two places is one element twice, and is looked into once: a flow that came to hold itself would never end.
        Assert.Equal(
            [(ReportErrorCode.DuplicateElementId, "$.root.children[1].id", "count")],
            Faults(With(new FlowElement { Id = "body", Children = [count, count] })));

        // What code can leave out that a text cannot.
        Assert.Equal(
            [(ReportErrorCode.MissingProperty, "$.queries[2]", null), (ReportErrorCode.MissingProperty, "$.root.children[0]", null),
                (ReportErrorCode.MissingTitle, "$.root.children[1].title", "rows"), (ReportErrorCode.MissingProperty, "$.root.children[1].levels[0]", "rows"),
                (ReportErrorCode.MissingProperty, "$.root.children[1].levels[1].columns[0]", "rows"),
                (ReportErrorCode.NoChildren, "$.root.children[2].children", "empty")],
            Faults(new ReportDefinition
            {
                Id = "calls",
                Title = "Calls",
                Queries = [.. queries, null!],
                Root = new FlowElement
                {
                    Id = "body",
                    Children =
                    [
                        null!,
                        new TableElement { Id = "rows", Title = null!, Query = "geography", Levels = [null!, new() { Node = "states", Columns = [null!] }] },
                        new FlowElement { Id = "empty", Children = null! },
                    ],
                },
            }));
    }
}
