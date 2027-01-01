using System.Text.Json;
using System.Text.Json.Nodes;
using AbcDw.Core.Tests.Semantic;
using AbcDw.Reporting;
using AbcDw.Semantic;
using Xunit;
using static AbcDw.Core.Tests.Reporting.ReportFixtures;

namespace AbcDw.Core.Tests.Reporting;

/// <summary>
/// The period a report declares that a reader may set: how it is written in version 2 of the
/// format while version 1 stays as it was, what can be wrong with it, how what a reader set
/// is read, and how it comes to narrow a query beside what the application narrows it by.
/// No data is read.
/// </summary>
public sealed class ReportParameterTests
{
    private static (string Code, string Path)[] Read(string json)
    {
        Assert.Null(ReportDocument.Read(json, out var errors));
        return errors.Select(error => (error.Code, error.Path)).ToArray();
    }

    private static string DatedChanged(Action<JsonObject> change)
    {
        var report = JsonNode.Parse(DatedCallPerformance)!.AsObject();
        change(report);
        return report.ToJsonString();
    }

    private static (string Code, string Path, string? Query)[] Faults(ReportDefinition report, SemanticModel? model = null) =>
        report.Describe(model ?? Calls).Errors.Select(error => (error.Code, error.Path, error.Query)).ToArray();

    private static (string Code, string Path, string? Query)[] Faults(Action<JsonObject> change, SemanticModel? model = null) => Faults(Dated(change), model);

    private static ReportValues Values(string json)
    {
        using var document = JsonDocument.Parse(json);
        var values = ReportValues.Read(document.RootElement, out var errors);
        Assert.Empty(errors);
        return Assert.IsType<ReportValues>(values);
    }

    private static (string Code, string Path)[] ValueFaults(string json)
    {
        using var document = JsonDocument.Parse(json);
        Assert.Null(ReportValues.Read(document.RootElement, out var errors));
        return errors.Select(error => (error.Code, error.Path)).ToArray();
    }

    private static ReportValues March(int from, int through, string parameter = "period") =>
        new() { Ranges = new Dictionary<string, DateRange> { [parameter] = new(new(2026, 3, from), new(2026, 3, through)) } };

    private static string[] Written(IReadOnlyList<QueryCondition> conditions) =>
        conditions.Select(each => $"{each.Id} {each.Entity} {ExpressionText.Write(each.Condition)}").ToArray();

    /// <summary>A model in which the call has no day it was placed on, as when the field was taken away after the report was saved.</summary>
    private static SemanticModel CallsWithoutTheDay() => CallFixture.CallModel(CallFixture.Calls with
    {
        EntityAttributeFields = [.. CallFixture.Calls.EntityAttributeFields.Where(field => field.Id != "placed-on")],
    });

    // The two versions of the format

    [Fact]
    public void AReportOfVersion1IsReadWrittenAndAskedAsItAlwaysWas()
    {
        var report = Parse(CallPerformance);
        Assert.Equal(1, report.SchemaVersion);
        Assert.Empty(report.Parameters);

        // Written again it is the text it was, to the letter, so that opening and saving it is no change.
        Assert.Equal(CallPerformance, ReportDocument.Write(report));
        Assert.DoesNotContain("parameters", ReportDocument.Write(report), StringComparison.Ordinal);
        Assert.True(report.Describe(Calls).IsValid);

        // Version 1 says no parameters: one that does is told to say the version that has them.
        var said = Changed(document => document["parameters"] = new JsonArray());
        Assert.Equal([(ReportErrorCode.UnknownProperty, "$.parameters")], Read(said));
        ReportDocument.Read(said, out var errors);
        Assert.Equal(
            "A report of version 1 of the format does not say 'parameters'. One that declares parameters says schemaVersion 2 or 3.", errors[0].Message);

        // Nor does a report of version 1 that was made in code have any.
        var period = Dated().Parameters;
        var made = new ReportDefinition { Id = report.Id, Title = report.Title, Parameters = period, Queries = report.Queries, Root = report.Root };
        Assert.Equal([(ReportErrorCode.ParametersNotInVersion, "$.parameters", null)], Faults(made));

        // What such a report holds is not lost when it is written, and what was written is no report of version 1.
        Assert.Equal([(ReportErrorCode.UnknownProperty, "$.parameters")], Read(ReportDocument.Write(made)));
    }

    [Fact]
    public void AReportOfVersion2SaysItsParametersAndIsWrittenTheSameWayEveryTime()
    {
        var report = Parse(DatedCallPerformance);
        Assert.Equal(2, report.SchemaVersion);
        var period = Assert.IsType<DateRangeParameter>(Assert.Single(report.Parameters));
        Assert.Equal(("period", "Call date"), (period.Id, period.Label));
        Assert.Equal([("overview", "placed-on"), ("geography", "placed-on")], period.Bindings.Select(binding => (binding.Query, binding.Path)));

        Assert.Equal(DatedCallPerformance, ReportDocument.Write(report));
        Assert.Equal(DatedCallPerformance, ReportDocument.Write(Parse(ReportDocument.Write(report))));
        Assert.True(report.Describe(Calls).IsValid);

        // The same report but for the version and the period: what it asks and shows is what version 1 asks and shows.
        var plain = Parse(CallPerformance);
        Assert.Equal(
            ReportDocument.Write(plain),
            ReportDocument.Write(new() { Id = report.Id, Title = report.Title, Queries = report.Queries, Root = report.Root }));

        // Version 2 says its parameters also when it has none, and is another text than version 1 then: neither is turned into the other.
        var none = DatedChanged(document => document["parameters"] = new JsonArray());
        var read = Parse(none);
        Assert.Equal(2, read.SchemaVersion);
        Assert.Empty(read.Parameters);
        Assert.True(read.Describe(Calls).IsValid);
        Assert.Contains("\"parameters\": []", ReportDocument.Write(read), StringComparison.Ordinal);
        Assert.Equal([(ReportErrorCode.MissingProperty, "$.parameters")], Read(DatedChanged(document => document.Remove("parameters"))));

        // A version after the latest is told of its version alone.
        Assert.Equal(
            [(ReportErrorCode.UnsupportedVersion, "$.schemaVersion")],
            Read(DatedChanged(document =>
            {
                document["schemaVersion"] = 4;
                document["inputs"] = new JsonArray();
                Period(document)["kind"] = "choice";
            })));
    }

    [Fact]
    public void AParameterIsWrittenAsOneOrItIsNoReport()
    {
        Assert.Equal([(ReportErrorCode.InvalidValue, "$.parameters")], Read(DatedChanged(report => report["parameters"] = "period")));
        Assert.Equal([(ReportErrorCode.InvalidValue, "$.parameters[0]")], Read(DatedChanged(report => report["parameters"]![0] = "period")));
        Assert.Equal([(ReportErrorCode.MissingKind, "$.parameters[0].kind")], Read(DatedChanged(report => Period(report).AsObject().Remove("kind"))));
        Assert.Equal([(ReportErrorCode.UnknownKind, "$.parameters[0].kind")], Read(DatedChanged(report => Period(report)["kind"] = "choice")));
        Assert.Equal(
            [(ReportErrorCode.MissingProperty, "$.parameters[0].id"), (ReportErrorCode.MissingProperty, "$.parameters[0].label"),
                (ReportErrorCode.MissingProperty, "$.parameters[0].bindings")],
            Read(DatedChanged(report => report["parameters"]![0] = new JsonObject { ["kind"] = "dateRange" })));
        Assert.Equal(
            [(ReportErrorCode.UnknownProperty, "$.parameters[0].default"), (ReportErrorCode.UnknownProperty, "$.parameters[0].bindings[0].operator"),
                (ReportErrorCode.MissingProperty, "$.parameters[0].bindings[1].field"), (ReportErrorCode.InvalidValue, "$.parameters[0].bindings[2]")],
            Read(DatedChanged(report =>
            {
                // What a reader set is never part of a report, nor is how a field is compared.
                Period(report)["default"] = new JsonObject { ["from"] = "2026-03-02", ["through"] = "2026-03-06" };
                Period(report)["bindings"]![0]!["operator"] = "between";
                Period(report)["bindings"]![1]!.AsObject().Remove("field");
                Period(report)["bindings"]!.AsArray().Add("geography");
            })));
        Assert.Equal([(ReportErrorCode.InvalidValue, "$.parameters[0].label")], Read(DatedChanged(report => Period(report)["label"] = 7)));
    }

    // What can be wrong with a parameter

    [Fact]
    public void AParameterHasAnIdALabelAndAtLeastOneBindingAndAReportHasOneParameterAtMost()
    {
        Assert.Equal([(ReportErrorCode.InvalidId, "$.parameters[0].id", null)], Faults(report => Period(report)["id"] = "Call Date"));
        Assert.Equal([(ReportErrorCode.InvalidId, "$.parameters[0].id", null)], Faults(report => Period(report)["id"] = new string('p', 91)));
        Assert.Empty(Faults(report => Period(report)["id"] = new string('p', 90)));

        // A parameter is named apart from queries and elements: it may have the ID of either.
        Assert.Empty(Faults(report => Period(report)["id"] = "overview"));
        Assert.Empty(Faults(report => Period(report)["id"] = "breakdown"));

        Assert.Equal([(ReportErrorCode.MissingLabel, "$.parameters[0].label", null)], Faults(report => Period(report)["label"] = " "));
        Assert.Equal([(ReportErrorCode.InvalidLabel, "$.parameters[0].label", null)], Faults(report => Period(report)["label"] = "Call\ndate"));
        Assert.Equal([(ReportErrorCode.InvalidLabel, "$.parameters[0].label", null)], Faults(report => Period(report)["label"] = new string('d', 201)));
        Assert.Equal([(ReportErrorCode.NoBindings, "$.parameters[0].bindings", null)], Faults(report => Period(report)["bindings"] = new JsonArray()));

        Assert.Equal(
            [(ReportErrorCode.TooManyParameters, "$.parameters[1]", null)],
            Faults(report =>
            {
                var second = Period(report).DeepClone();
                second["id"] = "other-period";
                report["parameters"]!.AsArray().Add(second);
            }));
    }

    [Fact]
    public void ABindingNamesAQueryOfTheReportOnceAndAFieldOfItsEntityThatHoldsOneDate()
    {
        const string first = "$.parameters[0].bindings[0]";
        const string second = "$.parameters[0].bindings[1]";

        // The report as it is: the field is one the entity has and holds a date, though no element shows it.
        Assert.True(Dated().Describe(Calls).IsValid);
        Assert.DoesNotContain("placed-on", ReportDocument.Write(Dated(report => report["parameters"] = new JsonArray())), StringComparison.Ordinal);

        Assert.Equal([(ReportErrorCode.UnknownQuery, $"{second}.query", "by-region")], Faults(report => Period(report)["bindings"]![1]!["query"] = "by-region"));
        Assert.Equal([(ReportErrorCode.DuplicateBinding, $"{second}.query", "overview")], Faults(report => Period(report)["bindings"]![1]!["query"] = "overview"));

        // A field the entity does not have, one of another entity reached through a field, and something said of all calls together.
        Assert.Equal([(ReportErrorCode.UnknownBindingField, $"{second}.field", "geography")], Faults(report => Period(report)["bindings"]![1]!["field"] = "placed-at"));
        Assert.Equal([(ReportErrorCode.UnknownBindingField, $"{first}.field", "overview")], Faults(report => Period(report)["bindings"]![0]!["field"] = "person.name"));
        Assert.Equal([(ReportErrorCode.UnknownBindingField, $"{first}.field", "overview")], Faults(report => Period(report)["bindings"]![0]!["field"] = "total-calls"));
        Assert.Equal([(ReportErrorCode.UnknownBindingField, $"{first}.field", "overview")], Faults(report => Period(report)["bindings"]![0]!["field"] = ""));

        // A field that holds something else than one date: a text, a number, a thing of another entity, a list.
        foreach (var field in new[] { "status", "duration", "person", "topics" })
        {
            Assert.Equal(
                [(ReportErrorCode.IncompatibleBindingField, $"{first}.field", "overview")], Faults(report => Period(report)["bindings"]![0]!["field"] = field));
        }

        var incompatible = Dated(report => Period(report)["bindings"]![0]!["field"] = "status").Describe(Calls).Errors[0];
        Assert.Equal(
            "Parameter 'period' is bound to field 'status' of entity 'call', which query 'overview' asks, which is Text. " +
            "A period narrows by a field that holds one date.",
            incompatible.Message);

        // Each binding is told of by itself, where it is.
        Assert.Equal(
            [(ReportErrorCode.IncompatibleBindingField, $"{first}.field", "overview"), (ReportErrorCode.UnknownBindingField, $"{second}.field", "geography")],
            Faults(report =>
            {
                Period(report)["bindings"]![0]!["field"] = "status";
                Period(report)["bindings"]![1]!["field"] = "placed-at";
            }));

        // A query that goes on to the entities of another population is not narrowed yet.
        var followed = Faults(report =>
        {
            var calls = QueryRoot(report, 1)["children"]![0]!["node"]!["children"]![0]!["node"]!.AsObject();
            calls["children"] = new JsonArray(new JsonObject
            {
                ["scope"] = "related",
                ["through"] = "person",
                ["node"] = new JsonObject
                {
                    ["id"] = "callee", ["kind"] = "members", ["source"] = new JsonObject { ["population"] = "people" },
                    ["fields"] = new JsonArray(new JsonObject { ["id"] = "name", ["path"] = "name" }),
                },
            });
        });
        Assert.Equal([(ReportErrorCode.UnsupportedBindingScope, $"{second}.query", "geography")], followed);

        // A query that is wrong is told of where it stands, and what is bound to it is not judged as well.
        var wrong = Faults(report => QueryRoot(report, 0)["source"]!["population"] = "meetings");
        Assert.DoesNotContain(wrong, fault => fault.Path.StartsWith("$.parameters", StringComparison.Ordinal));
        Assert.Contains(wrong, fault => fault.Path.StartsWith("$.queries[0]", StringComparison.Ordinal));

        // The model changes under a report that was saved: the report is still read, and says what its period no longer finds.
        Assert.Equal(
            [(ReportErrorCode.UnknownBindingField, $"{first}.field", "overview"), (ReportErrorCode.UnknownBindingField, $"{second}.field", "geography")],
            Faults(Dated(), CallsWithoutTheDay()));
    }

    // What a reader set, as it is written

    [Fact]
    public void ValuesAreReadAsTheTwoDaysOfEachParameterThatIsSet()
    {
        Assert.Empty(Values("{}").Ranges);
        var read = Values("""{ "period": { "from": "2026-03-02", "through": "2026-03-06" } }""");
        Assert.Equal(new DateRange(new(2026, 3, 2), new(2026, 3, 6)), Assert.Single(read.Ranges).Value);
        Assert.Equal("period", read.Ranges.Keys.Single());

        // One day is said twice. A leap day is a day, and the order of the two days is not for reading to judge.
        Assert.Equal(new DateRange(new(2024, 2, 29), new(2024, 2, 29)), Values("""{ "period": { "through": "2024-02-29", "from": "2024-02-29" } }""").Ranges["period"]);
        Assert.Equal(new DateRange(new(2026, 3, 6), new(2026, 3, 2)), Values("""{ "period": { "from": "2026-03-06", "through": "2026-03-02" } }""").Ranges["period"]);
    }

    [Fact]
    public void ValuesThatAreNotWrittenAsTwoDaysAreToldOfWhereTheyAre()
    {
        foreach (var json in new[] { "null", "[]", "\"period\"", "7" })
        {
            Assert.Equal([(ReportErrorCode.InvalidValue, "$.values")], ValueFaults(json));
        }

        // Nothing set is said by leaving the parameter out, not by a value that is none.
        foreach (var value in new[] { "null", "\"2026-03-02\"", "true" })
        {
            Assert.Equal([(ReportErrorCode.InvalidValue, "$.values.period")], ValueFaults($$"""{ "period": {{value}} }"""));
        }

        // A list is how the keys of a selection are written, so it is read, and told of where the values are used: a period takes its two days.
        var listed = Dated().ContextOf("overview", Values("""{ "period": ["2026-03-02", "2026-03-06"] }"""), null, Calls);
        Assert.Equal([(ReportErrorCode.IncompatibleValue, "$.values.period")], listed.ValueErrors.Select(error => (error.Code, error.Path)));
        Assert.Null(listed.Context);

        // A period says both of its days.
        Assert.Equal([(ReportErrorCode.MissingProperty, "$.values.period.through")], ValueFaults("""{ "period": { "from": "2026-03-02" } }"""));
        Assert.Equal([(ReportErrorCode.MissingProperty, "$.values.period.from")], ValueFaults("""{ "period": { "through": "2026-03-06" } }"""));
        Assert.Equal(
            [(ReportErrorCode.MissingProperty, "$.values.period.from"), (ReportErrorCode.MissingProperty, "$.values.period.through")],
            ValueFaults("""{ "period": {} }"""));
        Assert.Equal([(ReportErrorCode.InvalidValue, "$.values.period.through")], ValueFaults("""{ "period": { "from": "2026-03-02", "through": null } }"""));
        Assert.Equal([(ReportErrorCode.InvalidValue, "$.values.period.from")], ValueFaults("""{ "period": { "from": 20260302, "through": "2026-03-06" } }"""));

        // A day is a day of the calendar, written as one and as nothing more.
        foreach (var day in new[]
                 {
                     "2026-03-02T00:00:00", "2026-03-02T00:00:00Z", "2026-03-02 00:00", "2026-02-30", "2026-13-01", "2026-3-2", "02/03/2026", "20260302",
                     " 2026-03-02", "2026-03-02 ", "", "today", "0000-01-01", "２０２６-03-02",
                 })
        {
            Assert.Equal(
                [(ReportErrorCode.InvalidDate, "$.values.period.from")],
                ValueFaults($$"""{ "period": { "from": {{JsonSerializer.Serialize(day)}}, "through": "2026-03-06" } }"""));
        }

        // Nothing else is taken, least of all something that says how or what to narrow by.
        Assert.Equal(
            [(ReportErrorCode.UnknownProperty, "$.values.period.field"), (ReportErrorCode.UnknownProperty, "$.values.period.condition")],
            ValueFaults("""{ "period": { "from": "2026-03-02", "through": "2026-03-06", "field": "status", "condition": "equals(status, \"hot\")" } }"""));

        // Nothing is said twice: neither a parameter nor a day.
        Assert.Equal(
            [(ReportErrorCode.DuplicateProperty, "$.values.period")],
            ValueFaults("""{ "period": { "from": "2026-03-02", "through": "2026-03-06" }, "period": { "from": "2026-03-01", "through": "2026-03-10" } }"""));
        Assert.Equal(
            [(ReportErrorCode.DuplicateProperty, "$.values.period.from")],
            ValueFaults("""{ "period": { "from": "2026-03-02", "from": "2026-03-01", "through": "2026-03-06" } }"""));

        // Everything that is wrong is told at once.
        Assert.Equal(
            [(ReportErrorCode.InvalidDate, "$.values.period.from"), (ReportErrorCode.MissingProperty, "$.values.period.through"),
                (ReportErrorCode.InvalidValue, "$.values.other")],
            ValueFaults("""{ "period": { "from": "soon" }, "other": 1 }"""));
    }

    // What a query is asked under

    [Fact]
    public void WhatAReaderSetNarrowsEachQueryThePeriodIsBoundToByItsField()
    {
        var report = Dated();
        foreach (var query in new[] { "overview", "geography" })
        {
            var asked = report.ContextOf(query, March(2, 6), trusted: null, Calls);
            Assert.True(asked.IsUsable);
            Assert.Empty(asked.Context!.Restrictions);
            Assert.Equal(
                ["parameter-period call and(greater-than-or-equals(placed-on, 2026-03-02), less-than-or-equals(placed-on, 2026-03-06))"],
                Written(asked.Context.Filters));

            // The query is described under it: the entity and the field are those of the query's own root.
            Assert.True(report.Queries.Single(each => each.Id == query).Query.Describe(Calls, asked.Context).IsValid);

            // The same report, values, and model give the same context every time, to the letter.
            Assert.Equal(Written(asked.Context.Filters), Written(report.ContextOf(query, March(2, 6), trusted: null, Calls).Context!.Filters));
        }

        // One day is that day.
        Assert.Equal(
            ["parameter-period call equals(placed-on, 2026-03-06)"], Written(report.ContextOf("overview", March(6, 6), null, Calls).Context!.Filters));

        // Nothing set, by leaving the values out or saying none: nothing is added, and with nothing given there is no context at all.
        Assert.Null(report.ContextOf("overview", values: null, trusted: null, Calls).Context);
        Assert.Null(report.ContextOf("overview", ReportValues.None, trusted: null, Calls).Context);
        Assert.True(report.ContextOf("overview", values: null, trusted: null, Calls).IsUsable);
    }

    [Fact]
    public void AQueryThePeriodIsNotBoundToIsAskedAsIfNothingWereSet()
    {
        // The period narrows the table alone: the count stays the count of all calls.
        var report = Dated(document => Period(document)["bindings"]!.AsArray().RemoveAt(0));
        Assert.True(report.Describe(Calls).IsValid);

        var unbound = report.ContextOf("overview", March(2, 6), trusted: null, Calls);
        Assert.True(unbound.IsUsable);
        Assert.Null(unbound.Context);
        Assert.Single(report.ContextOf("geography", March(2, 6), trusted: null, Calls).Context!.Filters);

        // A report of version 1 declares nothing, and is asked as it always was.
        var plain = Report();
        Assert.Null(plain.ContextOf("geography", values: null, trusted: null, Calls).Context);
        Assert.True(plain.ContextOf("geography", ReportValues.None, trusted: null, Calls).IsUsable);
    }

    [Fact]
    public void AValueIsOfAParameterTheReportDeclaresAndAPeriodDoesNotEndBeforeItStarts()
    {
        var report = Dated();
        static (string Code, string Path)[] Wrong(ReportQueryContext asked)
        {
            Assert.False(asked.IsUsable);
            Assert.Null(asked.Context);
            Assert.Empty(asked.BindingErrors);
            return asked.ValueErrors.Select(error => (error.Code, error.Path)).ToArray();
        }

        Assert.Equal([(ReportErrorCode.UnknownParameter, "$.values.region")], Wrong(report.ContextOf("geography", March(2, 6, "region"), null, Calls)));
        Assert.Equal([(ReportErrorCode.ReversedRange, "$.values.period")], Wrong(report.ContextOf("geography", March(6, 2), null, Calls)));
        Assert.Equal(
            "The period given for 'period' ends on 2026-03-02, before it starts on 2026-03-06.",
            report.ContextOf("geography", March(6, 2), null, Calls).ValueErrors[0].Message);

        // What is wrong with the values is wrong whichever query is asked, also one they would not narrow.
        var tableOnly = Dated(document => Period(document)["bindings"]!.AsArray().RemoveAt(0));
        Assert.Equal([(ReportErrorCode.ReversedRange, "$.values.period")], Wrong(tableOnly.ContextOf("overview", March(6, 2), null, Calls)));
        Assert.Equal([(ReportErrorCode.UnknownParameter, "$.values.region")], Wrong(tableOnly.ContextOf("overview", March(2, 6, "region"), null, Calls)));

        // A report of version 1 declares no parameter, so it takes no value by any name. Nor does one of version 2 that declares none.
        Assert.Equal([(ReportErrorCode.UnknownParameter, "$.values.period")], Wrong(Report().ContextOf("geography", March(2, 6), null, Calls)));
        Assert.Equal(
            [(ReportErrorCode.UnknownParameter, "$.values.period")],
            Wrong(Dated(document => document["parameters"] = new JsonArray()).ContextOf("geography", March(2, 6), null, Calls)));

        // Several things wrong are told together, in the order of their names.
        var both = new ReportValues
        {
            Ranges = new Dictionary<string, DateRange>
            {
                ["region"] = new(new(2026, 3, 1), new(2026, 3, 2)),
                ["period"] = new(new(2026, 3, 6), new(2026, 3, 2)),
            },
        };
        Assert.Equal(
            [(ReportErrorCode.ReversedRange, "$.values.period"), (ReportErrorCode.UnknownParameter, "$.values.region")],
            Wrong(report.ContextOf("geography", both, null, Calls)));
    }

    [Fact]
    public void WhatTheApplicationNarrowsAQueryByStaysWhateverAReaderSetsOrClears()
    {
        var report = Dated();
        var onlyTheUs = new QueryCondition(
            "own-country", "call", CallFixture.Apply("equals", CallFixture.Field("person", "country"), CallFixture.Value(ValueKind.Text, "US")));
        var onlyLong = new QueryCondition(
            "long-calls", "call", CallFixture.Apply("greater-than", CallFixture.Field("duration"), CallFixture.Value(ValueKind.Number, "30")));
        var trusted = new QueryContext { Restrictions = [onlyTheUs], Filters = [onlyLong] };

        // Set: the application's restriction and filter are there as they were given, and the period comes after them, as a filter.
        var set = report.ContextOf("geography", March(2, 6), trusted, Calls);
        Assert.True(set.IsUsable);
        Assert.Same(onlyTheUs, Assert.Single(set.Context!.Restrictions));
        Assert.Equal(2, set.Context.Filters.Count);
        Assert.Same(onlyLong, set.Context.Filters[0]);
        Assert.Equal("parameter-period", set.Context.Filters[1].Id);
        Assert.True(report.Queries[1].Query.Describe(Calls, set.Context).IsValid);

        // Cleared, or never set: the very context the application gave. Nothing a reader does takes anything from it.
        Assert.Same(trusted, report.ContextOf("geography", values: null, trusted, Calls).Context);
        Assert.Same(trusted, report.ContextOf("geography", ReportValues.None, trusted, Calls).Context);
        Assert.Same(trusted, Report().ContextOf("geography", values: null, trusted, Calls).Context);

        // What was given is not changed by being used.
        Assert.Equal((1, 1), (trusted.Restrictions.Count, trusted.Filters.Count));

        // What the application gave of what the members lead to stays with the rest.
        var routed = new QueryPathFilter("chosen", ["calls"], CallFixture.Field("status"));
        var withAPath = report.ContextOf("geography", March(2, 6), new() { Restrictions = [onlyTheUs], PathFilters = [routed] }, Calls);
        Assert.Same(routed, Assert.Single(withAPath.Context!.PathFilters));
        Assert.Same(onlyTheUs, Assert.Single(withAPath.Context.Restrictions));

        // A restriction alone stays alone, and a value that is refused narrows nothing and gives no context to ask under.
        var restricted = new QueryContext { Restrictions = [onlyTheUs] };
        var narrowed = report.ContextOf("overview", March(6, 6), restricted, Calls).Context!;
        Assert.Same(onlyTheUs, Assert.Single(narrowed.Restrictions));
        Assert.Equal(["parameter-period call equals(placed-on, 2026-03-06)"], Written(narrowed.Filters));
        Assert.Null(report.ContextOf("overview", March(6, 2), restricted, Calls).Context);

        // Should the application ever name a restriction as the report names its filter, both are given on, and the
        // semantic layer refuses the query for the two of one ID: neither is dropped for the other, and nothing is read.
        var taken = new QueryContext { Restrictions = [new("parameter-period", "call", onlyTheUs.Condition)] };
        var clash = report.ContextOf("overview", March(2, 6), taken, Calls);
        Assert.Equal(["parameter-period"], clash.Context!.Restrictions.Select(each => each.Id));
        Assert.Equal(["parameter-period"], clash.Context.Filters.Select(each => each.Id));
        Assert.Contains(report.Queries[0].Query.Describe(Calls, clash.Context).Errors, error => error.Code == QueryErrorCode.DuplicateContextId);
    }

    [Fact]
    public void AQueryWhoseBindingNoLongerHoldsIsNotAskedWhetherOrNotAnythingIsSet()
    {
        var withoutTheDay = CallsWithoutTheDay();

        // The period narrows the table alone, and the field it narrows by is gone from the model.
        var report = Dated(document => Period(document)["bindings"]!.AsArray().RemoveAt(0));
        foreach (var values in new[] { null, ReportValues.None, March(2, 6) })
        {
            var table = report.ContextOf("geography", values, trusted: null, withoutTheDay);
            Assert.False(table.IsUsable);
            Assert.Null(table.Context);
            Assert.Empty(table.ValueErrors);
            var broken = Assert.Single(table.BindingErrors);
            Assert.Equal(
                (ReportErrorCode.UnknownBindingField, "$.parameters[0].bindings[0].field", "geography"), (broken.Code, broken.Path, broken.Query));
            Assert.Contains("is bound to field 'placed-on' of entity 'call'", broken.Message, StringComparison.Ordinal);

            // The count is bound to nothing, and is asked as ever.
            var count = report.ContextOf("overview", values, trusted: null, withoutTheDay);
            Assert.True(count.IsUsable);
            Assert.Null(count.Context);
        }

        // Something wrong with the parameter itself keeps every query it is bound to from being asked, and no other.
        var unnamed = new ReportDefinition
        {
            SchemaVersion = 2, Id = report.Id, Title = report.Title, Queries = report.Queries, Root = report.Root,
            Parameters = [new DateRangeParameter { Id = "Call Date", Label = "Call date", Bindings = [new() { Query = "geography", Path = "placed-on" }] }],
        };
        Assert.Equal(ReportErrorCode.InvalidId, Assert.Single(unnamed.ContextOf("geography", null, null, Calls).BindingErrors).Code);
        Assert.True(unnamed.ContextOf("overview", null, null, Calls).IsUsable);

        // A report made in code in version 1 with a period is not asked as if it had none.
        var made = new ReportDefinition { Id = report.Id, Title = report.Title, Queries = report.Queries, Root = report.Root, Parameters = report.Parameters };
        Assert.Equal(ReportErrorCode.ParametersNotInVersion, Assert.Single(made.ContextOf("geography", null, null, Calls).BindingErrors).Code);
        Assert.True(made.ContextOf("overview", null, null, Calls).IsUsable);

        // Nor is a query that cannot be described asked with a period set as if nothing narrowed it.
        var wrong = Dated(document => QueryRoot(document, 1)["source"]!["population"] = "meetings");
        var asked = wrong.ContextOf("geography", March(2, 6), null, Calls);
        Assert.False(asked.IsUsable);
        Assert.All(asked.BindingErrors, error => Assert.StartsWith("$.queries[1]", error.Path, StringComparison.Ordinal));
    }
}
