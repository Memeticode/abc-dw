using System.Text.Json;
using AbcDw.Core.Tests.Semantic;
using AbcDw.Semantic;
using Xunit;

namespace AbcDw.Engine.ContractTests;

/// <summary>
/// Queries of the semantic layer answered from a database: the calls and the people of the
/// fixtures that the tests of the core ask their queries of, in relations whose names say
/// nothing of what they hold, read through the entry point of the core.
/// </summary>
/// <remarks>
/// <para>
/// The calls are in a table the database holds to its key. The people are a dataset of a
/// data source, which is a view and is held to nothing, so their key is made sure of as a
/// page is read. A call leads to a person whose country and state are those the fixture
/// gives the call.
/// </para>
/// <para>
/// The tests have a database of their own that is set up: a database keeps one semantic
/// layer, and a query is read as the consumer, through what setting a database up makes.
/// </para>
/// </remarks>
public abstract class SemanticQueryContractTests(SqlEngineFixture engine) : SqlContractTests(engine), IAsyncLifetime
{
    private ISqlDbController? _database;

    protected override ISqlDbController Controller =>
        _database ?? throw new InvalidOperationException("The test has not been initialized.");

    protected SemanticController Semantic => new(Controller);

    public async ValueTask InitializeAsync()
    {
        _database = await Engine.GetOwnDatabaseAsync(nameof(SemanticQueryContractTests));
        await Semantic.SaveAsync(CallFixture.Person);
        await Semantic.SaveAsync(CallFixture.Call(CallFixture.OfAllCalls));
        await Semantic.SaveAsync(CallFixture.HotLeads());
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    // The fixtures

    protected static string Fixture(string name)
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
        {
            if (File.Exists(Path.Combine(folder.FullName, "AbcDw.slnx")))
            {
                return File.ReadAllText(
                    Path.Combine(folder.FullName, "tests", "AbcDw.Core.Tests", "Semantic", "Query", "Fixtures", name));
            }
        }

        throw new InvalidOperationException("No folder above the one the tests run in holds AbcDw.slnx.");
    }

    protected static SemanticQuery Query(string json)
    {
        var query = SemanticQueryDocument.ReadQuery(json, out var errors);
        Assert.Empty(errors);
        return query!;
    }

    /// <summary>A call of the fixture: its ID, where the person called is, and its status.</summary>
    private sealed record FixtureCall(long Id, string Country, string State, string Status);

    private static IReadOnlyList<FixtureCall> FixtureCalls()
    {
        using var rows = JsonDocument.Parse(Fixture("calls-by-country.rows.json"));
        return rows.RootElement.GetProperty("calls").EnumerateArray()
            .Select(call => new FixtureCall(
                call.GetProperty("id").GetInt64(),
                call.GetProperty("country").GetString()!,
                call.GetProperty("state").GetString()!,
                call.GetProperty("status").GetString()!))
            .ToArray();
    }

    /// <summary>The calls and the people as the database has them for one test.</summary>
    /// <param name="Calls">The table of the calls, which is a reference and has a key.</param>
    /// <param name="PeopleTable">The table the people are kept in, which no query reads.</param>
    /// <param name="People">The dataset of the people, which a query reads: a view, with no key.</param>
    protected sealed record Data(SqlObjectName Calls, SqlObjectName PeopleTable, SqlObjectName People);

    /// <summary>
    /// Makes the relations of the calls and the people, fills them from the fixture, and maps
    /// the two entities to them. There is one person for each state the fixture's calls go to,
    /// and each call leads to the person of its state.
    /// </summary>
    /// <param name="callColumns">The columns of the table of calls as they are written, for a test that needs one of another type.</param>
    protected async Task<Data> SeedAsync(string? callColumns = null)
    {
        var calls = new SqlObjectName("reference", Unique("contact"));
        await Engine.RunSqlAsync(
            Controller,
            $"CREATE TABLE reference.{calls.Name} ({callColumns ?? "contact_key bigint NOT NULL PRIMARY KEY, outcome varchar(20), seconds decimal(9, 2), made_on date, callee_ref int"})");
        await Engine.RunSqlAsync(Controller, $"GRANT SELECT ON reference.{calls.Name} TO abcdw_consumer");

        var source = new DataSource { Id = Unique("crm") };
        await new DataSourceController(Controller).CreateAsync(source);
        var landed = Unique("landed");
        var peopleTable = new SqlObjectName(landed, "party");
        await Controller.ExecuteAsync(new CreateSchemaCommand(landed));
        await Engine.RunSqlAsync(
            Controller, $"CREATE TABLE {landed}.party (party_key int, full_name varchar(40), nation varchar(10), region varchar(10))");

        var fixture = FixtureCalls();
        var places = fixture.Select(call => (call.Country, call.State)).Distinct().ToList();
        await InsertAsync(
            peopleTable,
            ["party_key", "full_name", "nation", "region"],
            places.Select((place, at) => new object?[] { at + 1, $"Person of {place.State}", place.Country, place.State }).ToArray());
        await InsertAsync(
            calls,
            ["contact_key", "outcome", "seconds", "made_on", "callee_ref"],
            fixture
                .Select(call => new object?[]
                {
                    call.Id, call.Status, 10m * call.Id, new DateOnly(2026, 3, (int)call.Id), places.IndexOf((call.Country, call.State)) + 1,
                })
                .ToArray());
        await new DataSourceController(Controller).RegisterAsync(
            source.Id, "party", peopleTable, [new("party_key"), new("full_name"), new("nation"), new("region")]);
        var people = SourceDataset.RelationOf(source.Id, "party");

        await Semantic.SaveAsync(Mapped(
            "call", calls, ("id", "contact_key"), ("status", "outcome"), ("duration", "seconds"), ("placed-on", "made_on"), ("person", "callee_ref")));
        await Semantic.SaveAsync(Mapped("person", people, ("id", "party_key"), ("name", "full_name"), ("country", "nation"), ("state", "region")));
        return new(calls, peopleTable, people);
    }

    protected static EntityMapping Mapped(string entity, SqlObjectName dataset, params (string Field, string Column)[] fields) => new()
    {
        Entity = entity,
        Core = new() { Dataset = dataset, Fields = fields.Select(field => new FieldColumn(field.Field, new(field.Column))).ToArray() },
    };

    protected Task InsertAsync(SqlObjectName table, string[] columns, params object?[][] rows) =>
        Controller.ExecuteAsync(new InsertRowsCommand(table, columns.Select(column => new SqlColumnName(column)).ToArray(), rows));

    protected Task<QueryPage> PageAsync(
        string json, QueryContext? context = null, string? node = null, int limit = 100, long offset = 0, params QueryRowKey[] ancestors) =>
        Semantic.ExecuteAsync(
            Query(json),
            context,
            new QueryPageRequest
            {
                Node = node ?? JsonDocument.Parse(json).RootElement.GetProperty("root").GetProperty("id").GetString()!,
                Ancestors = ancestors,
                Limit = limit,
                Offset = offset,
            });

    private static object?[] Of(QueryPage page, string output) => page.Rows.Select(row => row.Values[output]).ToArray();

    private static QueryCondition Condition(string id, string entity, Expression condition) => new(id, entity, condition);

    private static Expression CountryIs(string country) =>
        CallFixture.Apply("equals", CallFixture.Field("person", "country"), CallFixture.Value(ValueKind.Text, country));

    /// <summary>The members of all calls, showing who was called and the status, and not the key.</summary>
    private const string CallsWithoutTheirKey =
        """
        {
          "root": {
            "id": "calls", "kind": "members", "source": { "universalOf": "call" },
            "fields": [{ "id": "who", "path": "person.name" }, { "id": "status", "path": "status" }]
          }
        }
        """;

    // The fixture

    [Fact]
    public async Task TheHotLeadsAreTheFourHotCallsOfTheFixtureEachWithThePersonCalled()
    {
        await SeedAsync();

        var page = await PageAsync(Fixture("hot-leads.query.json"));

        Assert.True(page.IsRead, page.Failure?.Message);
        Assert.Equal("hot-leads", page.Node);
        Assert.Equal(["call-id", "person"], page.Columns.Select(column => column.Id));
        Assert.Equal(new object?[] { 1L, 4L, 5L, 6L }, Of(page, "call-id"));
        Assert.Equal(new object?[] { "Person of MA", "Person of NH", "Person of NH", "Person of ON" }, Of(page, "person"));
        Assert.False(page.HasMore);
        Assert.Empty(page.Children);

        // What tells a row apart is given beside what the row shows, under the name of the key field.
        Assert.All(page.Rows, row => Assert.Equal(["call-id", "person"], row.Values.Keys));
        Assert.Equal(new object?[] { 1L, 4L, 5L, 6L }, page.Rows.Select(row => row.Identity["id"]));

        // A page at a time: the same rows in the same order, and whether more follow.
        var first = await PageAsync(Fixture("hot-leads.query.json"), limit: 3);
        var second = await PageAsync(Fixture("hot-leads.query.json"), limit: 3, offset: 3);
        Assert.Equal(new object?[] { 1L, 4L, 5L }, Of(first, "call-id"));
        Assert.True(first.HasMore);
        Assert.Equal(new object?[] { 6L }, Of(second, "call-id"));
        Assert.False(second.HasMore);
        Assert.Equal((3L, 3), (second.Offset, second.Limit));
    }

    [Fact]
    public async Task WhatTellsARowApartIsReadAndKeptOutOfWhatTheRowShows()
    {
        var data = await SeedAsync();

        // A call to nobody, and one to someone who is not among the people: both keep their row.
        await InsertAsync(
            data.Calls,
            ["contact_key", "outcome", "seconds", "made_on", "callee_ref"],
            [11L, "hot", 1m, new DateOnly(2026, 3, 11), null],
            [12L, "cold", 2m, new DateOnly(2026, 3, 12), 99]);

        var page = await PageAsync(CallsWithoutTheirKey);

        // The key is no column of the page, and still orders the rows and tells each apart.
        Assert.True(page.IsRead, page.Failure?.Message);
        Assert.Equal(["who", "status"], page.Columns.Select(column => column.Id));
        Assert.All(page.Rows, row => Assert.Equal(["who", "status"], row.Values.Keys));
        Assert.Equal(Enumerable.Range(1, 12).Select(id => (object?)(long)id), page.Rows.Select(row => row.Identity["id"]));
        Assert.Equal(new object?[] { null, "hot" }, page.Rows[10].Values.Values);
        Assert.Equal(new object?[] { null, "cold" }, page.Rows[11].Values.Values);

        // One row at a time, every call is on one page and on no other.
        var seen = new List<object?>();
        for (var offset = 0; ; offset++)
        {
            var one = await PageAsync(CallsWithoutTheirKey, limit: 1, offset: offset);
            seen.AddRange(one.Rows.Select(row => row.Identity["id"]));
            if (!one.HasMore)
            {
                break;
            }
        }

        Assert.Equal(Enumerable.Range(1, 12).Select(id => (object?)(long)id), seen);

        // Ordered by who was called, the largest first: those with nobody come last, and the key still breaks every tie.
        var ordered = await PageAsync(
            """
            {
              "root": {
                "id": "calls", "kind": "members", "source": { "universalOf": "call" },
                "fields": [{ "id": "who", "path": "person.name" }],
                "sorts": [{ "output": "who", "direction": "descending" }]
              }
            }
            """);
        Assert.True(ordered.IsRead, ordered.Failure?.Message);
        Assert.Equal(
            new object?[] { 6L, 7L, 8L, 9L, 10L, 4L, 5L, 1L, 2L, 3L, 11L, 12L }, ordered.Rows.Select(row => row.Identity["id"]));
    }

    [Fact]
    public async Task WhatTheApplicationRequiresAndWhatThePersonSetNarrowTheRowsAndAQueryLiftsNeither()
    {
        await SeedAsync();
        var hotLeads = Fixture("hot-leads.query.json");
        var inTheStates = Condition("region", "call", CountryIs("US"));
        var fromTheFifth = Condition(
            "since", "call",
            CallFixture.Apply("greater-than-or-equals", CallFixture.Field("placed-on"), CallFixture.Value(ValueKind.Date, "2026-03-05")));

        // The restriction, the filter, and the condition of the population all hold for a row that is read.
        Assert.Equal(new object?[] { 1L, 4L, 5L }, Of(await PageAsync(hotLeads, new() { Restrictions = [inTheStates] }), "call-id"));
        Assert.Equal(new object?[] { 5L, 6L }, Of(await PageAsync(hotLeads, new() { Filters = [fromTheFifth] }), "call-id"));
        Assert.Equal(
            new object?[] { 5L }, Of(await PageAsync(hotLeads, new() { Restrictions = [inTheStates], Filters = [fromTheFifth] }), "call-id"));

        // A filter of the node itself is one more condition, and takes none away.
        var cold = await PageAsync(
            """
            {
              "root": {
                "id": "calls", "kind": "members", "source": { "universalOf": "call" },
                "filter": "not-equals(status, \"hot\")",
                "fields": [{ "id": "call-id", "path": "id" }]
              }
            }
            """,
            new() { Restrictions = [inTheStates] });
        Assert.True(cold.IsRead, cold.Failure?.Message);
        Assert.Equal(new object?[] { 2L, 3L }, Of(cold, "call-id"));

        // Text is compared as it is written: another capital or a space at the end is another country, which nobody is in.
        Assert.Empty((await PageAsync(hotLeads, new() { Restrictions = [Condition("region", "call", CountryIs("us"))] })).Rows);
        Assert.Empty((await PageAsync(hotLeads, new() { Restrictions = [Condition("region", "call", CountryIs("US "))] })).Rows);
    }

    [Fact]
    public async Task AStatusThatDiffersInACapitalOrASpaceIsNoHotLeadAndAColumnOfAFixedWidthIsReadWithoutItsFilling()
    {
        var data = await SeedAsync();
        await InsertAsync(
            data.Calls,
            ["contact_key", "outcome", "seconds", "made_on", "callee_ref"],
            [21L, "HOT", 1m, new DateOnly(2026, 3, 21), 1],
            [22L, "hot ", 1m, new DateOnly(2026, 3, 22), 1],
            [23L, " hot", 1m, new DateOnly(2026, 3, 23), 1]);

        Assert.Equal(new object?[] { 1L, 4L, 5L, 6L }, Of(await PageAsync(Fixture("hot-leads.query.json")), "call-id"));

        // The same calls with the status in a column of a fixed width, which the database fills with spaces:
        // "hot" is hot all the same, and is read as it was put in.
        var fixedWidth = await SeedAsync(
            "contact_key bigint NOT NULL PRIMARY KEY, outcome char(8), seconds decimal(9, 2), made_on date, callee_ref int");
        await InsertAsync(
            fixedWidth.Calls, ["contact_key", "outcome", "seconds", "made_on", "callee_ref"], [21L, "HOT", 1m, new DateOnly(2026, 3, 21), 1]);

        var page = await PageAsync(
            """
            {
              "root": {
                "id": "hot-leads", "kind": "members", "source": { "population": "hot-leads" },
                "fields": [{ "id": "call-id", "path": "id" }, { "id": "status", "path": "status" }]
              }
            }
            """);
        Assert.True(page.IsRead, page.Failure?.Message);
        Assert.Equal(new object?[] { 1L, 4L, 5L, 6L }, Of(page, "call-id"));
        Assert.All(Of(page, "status"), status => Assert.Equal("hot", status));
    }

    // What is asked of the database

    /// <summary>
    /// The statement of a page as the engine writes it, with the kinds of its values in a
    /// first line, and the names a test gave its relations put back to plain ones.
    /// </summary>
    private async Task<string> StatementAsync(Data data, string json, QueryContext? context = null)
    {
        var statement = await Semantic.GetStatementAsync(
            Query(json), context, new() { Node = JsonDocument.Parse(json).RootElement.GetProperty("root").GetProperty("id").GetString()! });
        Assert.NotNull(statement);
        return $"-- values: {string.Join(", ", statement.Parameters.Select((kind, at) => $"p{at} {kind}"))}\n{statement.Sql}"
            .Replace("\r\n", "\n")
            .Replace(data.Calls.Name, "contact")
            .Replace(data.People.Schema, "source_crm");
    }

    /// <summary>
    /// Sets a statement against the one kept for this engine in the Statements folder beside
    /// this file, so that what an engine is asked is read where it is reviewed, and a change
    /// to it is seen.
    /// </summary>
    private void AssertStatement(string name, string actual)
    {
        var engine = Controller.EngineName.Replace(" ", "").ToLowerInvariant();
        var file = $"{name}.{engine}.sql";
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
        {
            if (File.Exists(Path.Combine(folder.FullName, "AbcDw.slnx")))
            {
                var kept = Path.Combine(folder.FullName, "tests", "engines", "AbcDw.Engine.ContractTests", "Semantic", "Statements", file);
                var expected = File.Exists(kept) ? File.ReadAllText(kept).Replace("\r\n", "\n").TrimEnd('\n') : "";
                if (expected != actual)
                {
                    // What was written is left beside the tests that ran, to be read and, where it is right, kept.
                    File.WriteAllText(Path.Combine(AppContext.BaseDirectory, file), actual + "\n");
                }

                Assert.Equal(expected, actual);
                return;
            }
        }

        Assert.Fail("No folder above the one the tests run in holds AbcDw.slnx.");
    }

    [Fact]
    public async Task TheStatementOfAPageIsTheOneKeptForTheEngineAndHoldsNoValue()
    {
        var data = await SeedAsync();
        var restricted = new QueryContext { Restrictions = [Condition("region", "call", CountryIs("US"))] };

        var hotLeads = await StatementAsync(data, Fixture("hot-leads.query.json"), restricted);

        // The value the population states, and the one the application requires, are named and not written.
        Assert.DoesNotContain("'hot'", hotLeads);
        Assert.DoesNotContain("'US'", hotLeads);
        AssertStatement("hot-leads", hotLeads);

        // Nothing is written for a page that would not be read.
        Assert.Null(await Semantic.GetStatementAsync(Query(Fixture("hot-leads.query.json")), null, new() { Node = "no-such-node" }));
    }

    // What keeps a page from being read

    [Fact]
    public async Task NothingIsReadWhileAPersonHasTwoRowsOrARowHasNoKey()
    {
        var data = await SeedAsync();
        var hotLeads = Fixture("hot-leads.query.json");
        Assert.True((await PageAsync(hotLeads)).IsRead);

        // A second row for a person the calls lead to: each such call would be read twice.
        await InsertAsync(data.PeopleTable, ["party_key", "full_name", "nation", "region"], [1, "The same person again", "US", "MA"]);

        var repeated = await PageAsync(hotLeads);

        Assert.False(repeated.IsRead);
        Assert.Empty(repeated.Rows);
        Assert.Equal(QueryPageFailureCode.KeyDoesNotHold, repeated.Failure!.Code);
        Assert.StartsWith("The dataset entity 'person' is mapped to has more than one row for the same key", repeated.Failure.Message);

        // Where the data is kept is told apart from the message, for those who may know it.
        Assert.DoesNotContain("party", repeated.Failure.Message);
        Assert.Equal($"{data.People.Schema}.{data.People.Name} (party_key)", repeated.Failure.Physical);

        // A query that does not read the people is not kept from being read by them.
        var callsAlone = await PageAsync(
            """{ "root": { "id": "calls", "kind": "members", "source": { "universalOf": "call" }, "fields": [{ "id": "call-id", "path": "id" }] } }""");
        Assert.True(callsAlone.IsRead, callsAlone.Failure?.Message);
        Assert.Equal(10, callsAlone.Rows.Count);

        // A row with no key breaks it as a second row does.
        await Engine.RunSqlAsync(Controller, $"DELETE FROM {data.PeopleTable.Schema}.{data.PeopleTable.Name}");
        await InsertAsync(
            data.PeopleTable, ["party_key", "full_name", "nation", "region"], [1, "Person of MA", "US", "MA"], [null, "Nobody yet", "US", "MA"]);
        Assert.Equal(QueryPageFailureCode.KeyDoesNotHold, (await PageAsync(hotLeads)).Failure?.Code);
    }

    [Fact]
    public async Task WhatIsNotInTheDataOrIsNotReadYetIsToldAndIsAnotherThingThanAPageWithNoRows()
    {
        var data = await SeedAsync();
        var hotLeads = Fixture("hot-leads.query.json");

        // A page with no rows was read: nothing met what was asked.
        var none = await PageAsync(hotLeads, new() { Filters = [Condition("nowhere", "call", CountryIs("Atlantis"))] });
        Assert.True(none.IsRead);
        Assert.Empty(none.Rows);
        Assert.Equal(["call-id", "person"], none.Columns.Select(column => column.Id));

        // A node the query does not have, and rows above a node that is under none.
        Assert.Equal(QueryPageFailureCode.NodeNotFound, (await PageAsync(hotLeads, node: "states")).Failure?.Code);
        var forged = await PageAsync(
            hotLeads, ancestors: new QueryRowKey("countries", new Dictionary<string, object?> { ["country"] = "US" }));
        Assert.Equal(QueryPageFailureCode.InvalidPath, forged.Failure?.Code);
        Assert.Empty(forged.Rows);

        // A query that asks for what the layer does not have.
        var unknown = await PageAsync(
            """{ "root": { "id": "calls", "kind": "members", "source": { "universalOf": "call" }, "fields": [{ "id": "x", "path": "no-such-field" }] } }""");
        Assert.Equal(QueryPageFailureCode.InvalidQuery, unknown.Failure?.Code);
        Assert.NotEmpty(unknown.Failure!.Errors);

        // Rows of segment values, and the rows under a row, come with what follows.
        var countries = Fixture("calls-by-country.query.json");
        Assert.Equal(QueryPageFailureCode.NotReadYet, (await PageAsync(countries)).Failure?.Code);
        var calls = await PageAsync(
            countries,
            node: "calls",
            ancestors:
            [
                new("countries", new Dictionary<string, object?> { ["country"] = "US" }),
                new("states", new Dictionary<string, object?> { ["state"] = "MA" }),
            ]);
        Assert.Equal(QueryPageFailureCode.NotReadYet, calls.Failure?.Code);

        // Rows above that are not the rows the node is under: one too few, and a value of another kind.
        var short_ = await PageAsync(countries, node: "calls", ancestors: new QueryRowKey("countries", new Dictionary<string, object?> { ["country"] = "US" }));
        Assert.Equal(QueryPageFailureCode.InvalidPath, short_.Failure?.Code);
        var mistyped = await PageAsync(
            countries, node: "states", ancestors: new QueryRowKey("countries", new Dictionary<string, object?> { ["country"] = 7L }));
        Assert.Equal(QueryPageFailureCode.InvalidPath, mistyped.Failure?.Code);

        // An entity mapped to a table that is none of what a query reads: the table the people are kept in, not their dataset.
        await Semantic.SaveAsync(Mapped("person", data.PeopleTable, ("id", "party_key"), ("name", "full_name"), ("country", "nation"), ("state", "region")));
        var unbound = await PageAsync(hotLeads);
        Assert.Equal(QueryPageFailureCode.NotBound, unbound.Failure?.Code);
        var told = Assert.Single(unbound.Failure!.Diagnostics);
        Assert.Equal((BindingDiagnosticCode.DatasetNotEligible, "entity 'person'"), (told.Code, told.Reference));
        Assert.DoesNotContain("party", told.Message);
    }

    [Fact]
    public async Task ADatabaseThatLacksWhatAQueryIsReadThroughAsTheConsumerReadsNothing()
    {
        await SeedAsync();
        var hotLeads = Fixture("hot-leads.query.json");
        await Engine.RunSqlAsync(Controller, Engine.DropRunAsRoutineSql(AbcDwRoles.ConsumerReads));
        try
        {
            var page = await PageAsync(hotLeads);

            // Nothing is read as the login AbcDw connects with in its place.
            Assert.False(page.IsRead);
            Assert.Empty(page.Rows);
            Assert.Equal(QueryPageFailureCode.ConsumerReadsNotSetUp, page.Failure!.Code);
            Assert.Contains("set the database up again", page.Failure.Message);
        }
        finally
        {
            await new AbcDwDatabase(Controller).SetUpAsync();
        }

        Assert.Equal(4, (await PageAsync(hotLeads)).Rows.Count);
    }

    [Fact]
    public async Task ARequestForAPageThatCannotBeIsRefusedOutright()
    {
        var query = Query(Fixture("hot-leads.query.json"));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => Semantic.ExecuteAsync(query, null, new() { Node = "hot-leads", Limit = 0 }));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => Semantic.ExecuteAsync(query, null, new() { Node = "hot-leads", Limit = QueryPageRequest.MaxLimit + 1 }));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => Semantic.ExecuteAsync(query, null, new() { Node = "hot-leads", Offset = -1 }));
    }
}
