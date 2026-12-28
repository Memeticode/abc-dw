using System.Globalization;
using System.Text.Json.Nodes;
using AbcDw.Core.Tests.Semantic;
using AbcDw.Reporting;
using AbcDw.Semantic;
using Xunit;

namespace AbcDw.Engine.ContractTests;

/// <summary>
/// The period a report declares, read from a database: the call report in version 2 of the
/// format, whose period narrows both of its queries by the day a call was placed on, asked
/// with what a reader set and with what an application restricts a reader to.
/// </summary>
/// <remarks>
/// <para>
/// Each page is asked the way every reading of a report asks it: the report makes the
/// context of the query from the values and from what the application gave, and the semantic
/// layer reads the query under it.
/// </para>
/// <para>
/// The data is that of the fixtures: ten calls, the call of ID n placed on the n-th of March
/// 2026, to the people of three states of two countries, four of them hot: 1, 4, 5, and 6.
/// One more call has no day, which a period that is set never takes.
/// </para>
/// </remarks>
public abstract class ReportDateRangeContractTests(SqlEngineFixture engine) : SqlContractTests(engine), IAsyncLifetime
{
    private ISqlDbController? _database;
    private ReportDefinition? _report;

    protected override ISqlDbController Controller =>
        _database ?? throw new InvalidOperationException("The test has not been initialized.");

    private SemanticController Semantic => new(Controller);

    private ReportDefinition Report => _report ?? throw new InvalidOperationException("The test has not been initialized.");

    /// <summary>The calls: their ID, where the person called is, and whether they are hot. The call of ID n was placed on the n-th of March.</summary>
    private static readonly (int Id, string Country, string State, bool IsHot)[] Calls =
    [
        (1, "US", "MA", true), (2, "US", "MA", false), (3, "US", "MA", false), (4, "US", "NH", true), (5, "US", "NH", true),
        (6, "CA", "ON", true), (7, "CA", "ON", false), (8, "CA", "ON", false), (9, "CA", "ON", false), (10, "CA", "ON", false),
    ];

    public async ValueTask InitializeAsync()
    {
        _database = await Engine.GetOwnDatabaseAsync(nameof(ReportDateRangeContractTests));
        await Semantic.SaveAsync(CallFixture.Person);
        await Semantic.SaveAsync(CallFixture.Call(CallFixture.OfAllCalls));
        await Semantic.SaveAsync(CallFixture.HotLeads());

        var calls = new SqlObjectName("reference", Unique("contact"));
        var people = new SqlObjectName("reference", Unique("party"));
        await Engine.RunSqlAsync(
            Controller,
            $"CREATE TABLE reference.{calls.Name} (contact_key bigint NOT NULL PRIMARY KEY, outcome varchar(20), seconds decimal(9, 2), made_on date, callee_ref int)");
        await Engine.RunSqlAsync(
            Controller, $"CREATE TABLE reference.{people.Name} (party_key int NOT NULL PRIMARY KEY, full_name varchar(40), nation varchar(10), region varchar(10))");
        await Engine.RunSqlAsync(Controller, $"GRANT SELECT ON reference.{calls.Name} TO abcdw_consumer");
        await Engine.RunSqlAsync(Controller, $"GRANT SELECT ON reference.{people.Name} TO abcdw_consumer");

        var places = Calls.Select(call => (call.Country, call.State)).Distinct().ToList();
        await InsertAsync(
            people, ["party_key", "full_name", "nation", "region"],
            places.Select((place, at) => new object?[] { at + 1, $"Person of {place.State}", place.Country, place.State }).ToArray());
        await InsertAsync(
            calls, ["contact_key", "outcome", "seconds", "made_on", "callee_ref"],
            Calls
                .Select(call => new object?[]
                {
                    (long)call.Id, call.IsHot ? "hot" : "cold", 10m * call.Id, new DateOnly(2026, 3, call.Id), places.IndexOf((call.Country, call.State)) + 1,
                })
                .ToArray());

        static EntityMapping Mapped(string entity, SqlObjectName dataset, params (string Field, string Column)[] fields) => new()
        {
            Entity = entity,
            Core = new() { Dataset = dataset, Fields = fields.Select(field => new FieldColumn(field.Field, new(field.Column))).ToArray() },
        };

        await Semantic.SaveAsync(Mapped(
            "call", calls, ("id", "contact_key"), ("status", "outcome"), ("duration", "seconds"), ("placed-on", "made_on"), ("person", "callee_ref")));
        await Semantic.SaveAsync(Mapped("person", people, ("id", "party_key"), ("name", "full_name"), ("country", "nation"), ("state", "region")));
        _calls = calls;

        // The call report with its period, and one calculation more, for these tests: the calls of a state over all the calls there are.
        var written = JsonNode.Parse(Fixture())!.AsObject();
        written["queries"]![1]!["query"]!["root"]!["children"]![0]!["node"]!["calculations"]!.AsArray().Add(new JsonObject
        {
            ["id"] = "share-of-all",
            ["divide"] = new JsonArray(
                new JsonObject { ["attribute"] = "total-calls", ["scope"] = "current" },
                new JsonObject { ["attribute"] = "total-calls", ["scope"] = "total" }),
        });
        _report = ReportDocument.Read(written.ToJsonString(), out var errors);
        Assert.Empty(errors);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private SqlObjectName _calls;

    private static string Fixture()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
        {
            if (File.Exists(Path.Combine(folder.FullName, "AbcDw.slnx")))
            {
                return File.ReadAllText(Path.Combine(
                    folder.FullName, "tests", "AbcDw.Core.Tests", "Reporting", "Fixtures", "call-performance.v2.report.json"));
            }
        }

        throw new InvalidOperationException("No folder above the one the tests run in holds AbcDw.slnx.");
    }

    private Task InsertAsync(SqlObjectName table, string[] columns, params object?[][] rows) =>
        Controller.ExecuteAsync(new InsertRowsCommand(table, columns.Select(column => new SqlColumnName(column)).ToArray(), rows));

    /// <summary>The period from one day of March 2026 to another, both taken.</summary>
    private static ReportValues March(int from, int through) =>
        new() { Ranges = new Dictionary<string, DateRange> { ["period"] = new(new(2026, 3, from), new(2026, 3, through)) } };

    /// <summary>What an application restricts a reader to: the calls to people in the United States.</summary>
    private static readonly QueryContext OnlyTheUs = new()
    {
        Restrictions =
        [
            new("own-country", "call", CallFixture.Apply("equals", CallFixture.Field("person", "country"), CallFixture.Value(ValueKind.Text, "US"))),
        ],
    };

    /// <summary>Reads a page of a node of a query of the report, as every reading of a report does.</summary>
    private async Task<QueryPage> PageAsync(
        string query, string node, ReportValues? values, QueryContext? trusted = null, QueryRowKey[]? under = null, string? version = null,
        int limit = 100, long offset = 0)
    {
        var model = (await Semantic.GetAsync()).Model;
        var asked = Report.ContextOf(query, values, trusted, model);
        Assert.True(asked.IsUsable, string.Join(" ", asked.ValueErrors.Concat(asked.BindingErrors).Select(error => error.Message)));
        return await Semantic.ExecuteAsync(
            Report.Queries.Single(each => each.Id == query).Query,
            asked.Context,
            new() { Node = node, Ancestors = under ?? [], Version = version, Limit = limit, Offset = offset });
    }

    private async Task<long> CountAsync(ReportValues? values, QueryContext? trusted = null)
    {
        var page = await PageAsync("overview", "summary", values, trusted);
        Assert.True(page.IsRead, page.Failure?.Message);
        return Convert.ToInt64(Assert.Single(page.Rows).Values["calls"], CultureInfo.InvariantCulture);
    }

    /// <summary>The rows of a page as text, each as its label, its calls, its hot leads, and the shares asked for, worked out to two places.</summary>
    private static string[] Rows(QueryPage page, params string[] shares)
    {
        Assert.True(page.IsRead, page.Failure?.Message);
        static string Share(object? value) => value is null ? "none" : Convert.ToDecimal(value, CultureInfo.InvariantCulture).ToString("0.##", CultureInfo.InvariantCulture);
        return page.Rows
            .Select(row => string.Join(
                " ",
                new[] { $"{row.Values["label"]}", $"{row.Values["calls"]}", $"{row.Values["hot"]}" }.Concat(shares.Select(share => Share(row.Values[share])))))
            .ToArray();
    }

    private static QueryRowKey Row(QueryPage page, string label) =>
        new(page.Node, page.Rows.Single(row => Equals(row.Values["label"], label)).Identity);

    private static object?[] Ids(QueryPage page)
    {
        Assert.True(page.IsRead, page.Failure?.Message);
        return page.Rows.Select(row => (object?)Convert.ToInt64(row.Values["call-id"], CultureInfo.InvariantCulture)).ToArray();
    }

    [Fact]
    public async Task APeriodNarrowsTheNumberAndEveryLevelOfTheTableAndEveryShareIsOfWhatIsLeft()
    {
        // Nothing set, by no values and by values that say nothing: all ten calls.
        foreach (var none in new[] { null, ReportValues.None })
        {
            Assert.Equal(10, await CountAsync(none));
            var all = await PageAsync("geography", "countries", none);
            Assert.Equal(["CA 5 1 0.2", "US 5 3 0.6"], Rows(all, "hot-rate"));
            Assert.Equal(
                ["MA 3 1 0.33 0.6 0.3", "NH 2 2 1 0.4 0.2"],
                Rows(await PageAsync("geography", "states", none, under: [Row(all, "US")], version: all.Version), "hot-rate", "share-of-parent", "share-of-all"));
        }

        // The 2nd to the 6th, both days taken: calls 2 to 6. The number and the table are narrowed alike.
        var period = March(2, 6);
        Assert.Equal(5, await CountAsync(period));
        var countries = await PageAsync("geography", "countries", period);
        Assert.Equal(["CA 1 1 1", "US 4 2 0.5"], Rows(countries, "hot-rate"));

        // Under the United States: a hot lead is counted among the calls of the period, and so is what it is a rate of.
        // A state's share is of the calls of its country in the period, and of all the calls of the period.
        var states = await PageAsync("geography", "states", period, under: [Row(countries, "US")], version: countries.Version);
        Assert.Equal(["MA 2 0 0 0.5 0.4", "NH 2 2 1 0.5 0.4"], Rows(states, "hot-rate", "share-of-parent", "share-of-all"));
        Assert.Equal(new object?[] { 2L, 3L }, Ids(await PageAsync("geography", "calls", period, under: [Row(countries, "US"), Row(states, "MA")], version: states.Version)));
        Assert.Equal(new object?[] { 4L, 5L }, Ids(await PageAsync("geography", "calls", period, under: [Row(countries, "US"), Row(states, "NH")], version: states.Version)));

        // A page of one row: what the row is a share of is not what the page shows.
        var second = await PageAsync("geography", "states", period, under: [Row(countries, "US")], version: countries.Version, limit: 1, offset: 1);
        Assert.Equal(["NH 2 2 1 0.5 0.4"], Rows(second, "hot-rate", "share-of-parent", "share-of-all"));
        Assert.False(second.HasMore);

        // One day, said twice, is that day: call 6, to Ontario.
        var theSixth = March(6, 6);
        Assert.Equal(1, await CountAsync(theSixth));
        var onTheSixth = await PageAsync("geography", "countries", theSixth);
        Assert.Equal(["CA 1 1 1"], Rows(onTheSixth, "hot-rate"));
        var inCanada = await PageAsync("geography", "states", theSixth, under: [Row(onTheSixth, "CA")], version: onTheSixth.Version);
        Assert.Equal(["ON 1 1 1 1 1"], Rows(inCanada, "hot-rate", "share-of-parent", "share-of-all"));
        Assert.Equal(new object?[] { 6L }, Ids(await PageAsync("geography", "calls", theSixth, under: [Row(onTheSixth, "CA"), Row(inCanada, "ON")], version: inCanada.Version)));

        // A period no call was placed in: the number is zero, and the table is read and has no rows.
        var later = March(11, 12);
        Assert.Equal(0, await CountAsync(later));
        var none2 = await PageAsync("geography", "countries", later);
        Assert.True(none2.IsRead, none2.Failure?.Message);
        Assert.Empty(none2.Rows);

        // A call with no day is a call, and is in no period.
        await InsertAsync(_calls, ["contact_key", "outcome", "seconds", "made_on", "callee_ref"], [11L, "hot", 110m, null, 1]);
        Assert.Equal(11, await CountAsync(null));
        Assert.Equal(10, await CountAsync(March(1, 31)));
        Assert.Equal(5, await CountAsync(period));
        Assert.Equal(["CA 1 1 1", "US 4 2 0.5"], Rows(await PageAsync("geography", "countries", period), "hot-rate"));
    }

    [Fact]
    public async Task WhatAnApplicationRestrictsAReaderToHoldsWhateverPeriodIsSetOrCleared()
    {
        // Restricted to the United States, with the 2nd to the 6th set: the four calls there in the period, and no row of Canada.
        var period = March(2, 6);
        Assert.Equal(4, await CountAsync(period, OnlyTheUs));
        var countries = await PageAsync("geography", "countries", period, OnlyTheUs);
        Assert.Equal(["US 4 2 0.5"], Rows(countries, "hot-rate"));

        // Everything a reader may see is the United States, so a state's share of all is its share of the country.
        var states = await PageAsync("geography", "states", period, OnlyTheUs, [Row(countries, "US")], countries.Version);
        Assert.Equal(["MA 2 0 0 0.5 0.5", "NH 2 2 1 0.5 0.5"], Rows(states, "hot-rate", "share-of-parent", "share-of-all"));
        Assert.Equal(
            ["NH 2 2 1 0.5 0.5"],
            Rows(await PageAsync("geography", "states", period, OnlyTheUs, [Row(countries, "US")], countries.Version, limit: 1, offset: 1), "hot-rate", "share-of-parent", "share-of-all"));

        // The period is cleared: the five calls in the United States, and still no row of Canada.
        foreach (var cleared in new[] { null, ReportValues.None })
        {
            Assert.Equal(5, await CountAsync(cleared, OnlyTheUs));
            Assert.Equal(["US 5 3 0.6"], Rows(await PageAsync("geography", "countries", cleared, OnlyTheUs), "hot-rate"));
        }

        // A period in which only Canada was called: nothing, and not Canada.
        Assert.Equal(0, await CountAsync(March(6, 10), OnlyTheUs));
        Assert.Empty((await PageAsync("geography", "countries", March(6, 10), OnlyTheUs)).Rows);

        // A row of Canada that was read by someone who may see it is no row to read under for someone restricted, with or without a period.
        var unrestricted = await PageAsync("geography", "countries", period);
        foreach (var values in new[] { period, null })
        {
            var forged = await PageAsync("geography", "states", values, OnlyTheUs, [Row(unrestricted, "CA")]);
            Assert.Equal(QueryPageFailureCode.PathNotFound, forged.Failure?.Code);
            Assert.Empty(forged.Rows);
        }
    }

    [Fact]
    public async Task RowsReadUnderOnePeriodAreNotOpenedUnderAnother()
    {
        var period = March(2, 6);
        var countries = await PageAsync("geography", "countries", period);
        var all = await PageAsync("geography", "countries", null);

        // The mark of a page says what it was read under, the period among it: the same period gives the same mark, another gives another.
        Assert.Equal(countries.Version, (await PageAsync("geography", "countries", March(2, 6))).Version);
        Assert.NotEqual(countries.Version, all.Version);
        Assert.NotEqual(countries.Version, (await PageAsync("geography", "countries", March(2, 7))).Version);

        // A row that was read under the period is not opened once the period is another, or is cleared.
        foreach (var other in new[] { March(6, 6), null })
        {
            var stale = await PageAsync("geography", "states", other, under: [Row(countries, "US")], version: countries.Version);
            Assert.Equal(QueryPageFailureCode.StaleRequest, stale.Failure?.Code);
            Assert.Empty(stale.Rows);
        }

        // Without the mark, a row that the new period leaves no calls for is no row any more.
        var gone = await PageAsync("geography", "states", March(6, 6), under: [Row(countries, "US")]);
        Assert.Equal(QueryPageFailureCode.PathNotFound, gone.Failure?.Code);
    }
}
