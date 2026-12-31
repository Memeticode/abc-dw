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
public abstract class SemanticQueryContractTests(SqlEngineFixture engine) : SemanticQueryContractBase(engine)
{
    protected override string Database => nameof(SemanticQueryContractTests);

    public override async ValueTask InitializeAsync()
    {
        await base.InitializeAsync();
        await Semantic.SaveAsync(CallFixture.People);
        await Semantic.SaveAsync(CallFixture.Calls);
    }

    // The fixtures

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
    /// the two populations to them. There is one person for each state the fixture's calls go to,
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
        await new DatabaseSourceController(Controller).CreateAsync(source);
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
        await new DatabaseSourceController(Controller).RegisterAsync(
            source.Id, "party", peopleTable, [new("party_key"), new("full_name"), new("nation"), new("region")]);
        var people = SourceDataset.RelationOf(source.Id, "party");

        await Semantic.SaveAsync(Mapped(
            "calls", calls, ("id", "contact_key"), ("status", "outcome"), ("duration", "seconds"), ("placed-on", "made_on"), ("person", "callee_ref")));
        await Semantic.SaveAsync(Mapped("people", people, ("id", "party_key"), ("name", "full_name"), ("country", "nation"), ("state", "region")));
        return new(calls, peopleTable, people);
    }

    private static Expression CountryIs(string country) =>
        CallFixture.Apply("equals", CallFixture.Field("person", "country"), CallFixture.Value(ValueKind.Text, country));

    /// <summary>The members of all calls, showing who was called and the status, and not the key.</summary>
    private const string CallsWithoutTheirKey =
        """
        {
          "root": {
            "id": "calls", "kind": "members", "source": { "population": "calls" },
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
                "id": "calls", "kind": "members", "source": { "population": "calls" },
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

        // The restriction, the filter, and the filter of the node all hold for a row that is read.
        Assert.Equal(new object?[] { 1L, 4L, 5L }, Of(await PageAsync(hotLeads, new() { Restrictions = [inTheStates] }), "call-id"));
        Assert.Equal(new object?[] { 5L, 6L }, Of(await PageAsync(hotLeads, new() { Filters = [fromTheFifth] }), "call-id"));
        Assert.Equal(
            new object?[] { 5L }, Of(await PageAsync(hotLeads, new() { Restrictions = [inTheStates], Filters = [fromTheFifth] }), "call-id"));

        // A filter of the node itself is one more condition, and takes none away.
        var cold = await PageAsync(
            """
            {
              "root": {
                "id": "calls", "kind": "members", "source": { "population": "calls" },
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
                "id": "hot-leads", "kind": "members", "source": { "population": "calls" }, "filter": "equals(status, \"hot\")",
                "fields": [{ "id": "call-id", "path": "id" }, { "id": "status", "path": "status" }]
              }
            }
            """);
        Assert.True(page.IsRead, page.Failure?.Message);
        Assert.Equal(new object?[] { 1L, 4L, 5L, 6L }, Of(page, "call-id"));
        Assert.All(Of(page, "status"), status => Assert.Equal("hot", status));
    }

    // Rows of segment values

    /// <summary>The rows the fixture says a node of calls by country gives, by the name of each output.</summary>
    // Counting the rows of a node and searching them, which a list of things on a page asks for

    /// <summary>A page that also says how many rows its node has in all.</summary>
    private Task<QueryPage> CountedAsync(string json, int limit = 100, long offset = 0) =>
        Semantic.ExecuteAsync(
            Query(json),
            context: null,
            new QueryPageRequest
            {
                Node = JsonDocument.Parse(json).RootElement.GetProperty("root").GetProperty("id").GetString()!,
                Limit = limit,
                Offset = offset,
                IncludeTotal = true,
            });

    /// <summary>All calls, each with its number and who was called, narrowed by a condition.</summary>
    private static string CallsWhere(string condition) =>
        $$"""
        {
          "root": {
            "id": "calls", "kind": "members", "source": { "population": "calls" },
            "fields": [{ "id": "id", "path": "id" }, { "id": "who", "path": "person.name" }],
            "filter": {{JsonSerializer.Serialize(condition)}}
          }
        }
        """;

    [Fact]
    public async Task APageSaysHowManyRowsThereAreInAllWhenThatIsAskedFor()
    {
        await SeedAsync();
        var hot = Fixture("hot-leads.query.json");

        var first = await CountedAsync(hot, limit: 3);
        var last = await CountedAsync(hot, limit: 3, offset: 3);
        var past = await CountedAsync(hot, limit: 3, offset: 9);
        var notAsked = await PageAsync(hot, limit: 3);
        var countries = await CountedAsync(Countries(), limit: 1);
        var none = await CountedAsync(CallsWhere("equals(status, \"lost\")"));

        // Every page says the same number, whichever rows it holds.
        Assert.True(first.IsRead, first.Failure?.Message);
        Assert.Equal(4L, first.Total);
        Assert.Equal((3, true), (first.Rows.Count, first.HasMore));
        Assert.Equal(4L, last.Total);
        Assert.Equal((1, false), (last.Rows.Count, last.HasMore));

        // A page past the last row holds no row to say it, and a page that was not asked does not count.
        Assert.True(past.IsRead, past.Failure?.Message);
        Assert.Empty(past.Rows);
        Assert.Null(past.Total);
        Assert.Null(notAsked.Total);

        // The rows of a node that groups are its groups, and a node with no row has none.
        Assert.True(countries.IsRead, countries.Failure?.Message);
        Assert.Equal(2L, countries.Total);
        Assert.Single(countries.Rows);
        Assert.True(none.IsRead, none.Failure?.Message);
        Assert.Equal(0L, none.Total);
        Assert.Empty(none.Rows);
    }

    [Fact]
    public async Task ATextIsSearchedWhateverItsCapitalsAndWhatIsNotThereIsFoundAsNothing()
    {
        var data = await SeedAsync();

        // A person whose name holds what has a meaning in a pattern, and a call to nobody.
        await InsertAsync(data.PeopleTable, ["party_key", "full_name", "nation", "region"], [60, "100%_sure [x]", "US", "VT"]);
        await InsertAsync(
            data.Calls,
            ["contact_key", "outcome", "seconds", "made_on", "callee_ref"],
            [41L, "cold", 1m, new DateOnly(2026, 3, 21), 60],
            [42L, "cold", 1m, new DateOnly(2026, 3, 22), null]);
        async Task<object?[]> NumbersAsync(string condition)
        {
            var page = await CountedAsync(CallsWhere(condition));
            Assert.True(page.IsRead, page.Failure?.Message);
            Assert.Equal(page.Rows.Count, page.Total);
            return Of(page, "id");
        }

        // A search takes no notice of capitals, where a comparison tells two texts apart exactly.
        Assert.Equal(new object?[] { 4L, 5L }, await NumbersAsync("contains(person.name, \"OF nh\")"));
        Assert.Equal(new object?[] { 1L, 2L, 3L }, await NumbersAsync("contains(person.state, \"ma\")"));
        Assert.Empty(await NumbersAsync("equals(person.state, \"ma\")"));
        Assert.Equal(new object?[] { 1L, 4L, 5L, 6L }, await NumbersAsync("starts-with(status, \"H\")"));
        Assert.Empty(await NumbersAsync("starts-with(status, \"ot\")"));

        // What is looked for is taken as it is written: a percent sign, an underscore, and a bracket are themselves.
        Assert.Equal(new object?[] { 41L }, await NumbersAsync("contains(person.name, \"0%_s\")"));
        Assert.Equal(new object?[] { 41L }, await NumbersAsync("contains(person.name, \"[x]\")"));
        Assert.Empty(await NumbersAsync("contains(person.name, \"1__%\")"));

        // Nothing is found as nothing: the call to nobody, and with it what is said of who was called.
        Assert.Equal(new object?[] { 42L }, await NumbersAsync("is-empty(person)"));
        Assert.Equal(new object?[] { 42L }, await NumbersAsync("is-empty(person.name)"));
        Assert.Equal(
            new object?[] { 41L },
            await NumbersAsync("and(not(is-empty(person)), equals(status, \"cold\"), starts-with(person.name, \"100\"))"));
        // A search of nothing finds nothing, and its opposite does not find it either.
        Assert.DoesNotContain(42L, await NumbersAsync("contains(person.name, \"person\")"));
    }

    // What stands for a thing

    /// <summary>The person, with the field that stands for one where it is shown, and more fields when given.</summary>
    private static Population PersonShownBy(string field, params EntityAttributeField[] more) => CallFixture.People with
    {
        EntityAttributeFields = [.. CallFixture.People.EntityAttributeFields, .. more],
        RepresentationField = field,
    };

    [Fact]
    public async Task AThingIsShownByWhatStandsForItBesideItsKeyAndByItsKeyAloneWhereThatCannotBeRead()
    {
        await SeedAsync();
        const string calls =
            """
            {
              "root": {
                "id": "calls", "kind": "members", "source": { "population": "calls" },
                "fields": [{ "id": "id", "path": "id" }, { "id": "who", "path": "person" }],
                "sorts": [{ "output": "who", "direction": "descending" }]
              }
            }
            """;

        // Nothing stands for a person yet: the output is the key, and nothing more is said or read.
        var plain = await PageAsync(calls);
        Assert.True(plain.IsRead, plain.Failure?.Message);
        Assert.Empty(plain.Representations);
        Assert.All(plain.Rows, row => Assert.Empty(row.Shown));

        // The name stands for a person: it is read beside the key, and the rows are ordered by it, which is what they show.
        await Semantic.SaveAsync(PersonShownBy("name"));
        var page = await PageAsync(calls);
        Assert.True(page.IsRead, page.Failure?.Message);
        Assert.Equal([new QueryPageRepresentation("who", "person", "name", ValueKind.Text, null)], page.Representations);
        Assert.Equal(
            Enumerable.Repeat<object?>("Person of ON", 5).Concat(Enumerable.Repeat<object?>("Person of NH", 2))
                .Concat(Enumerable.Repeat<object?>("Person of MA", 3)),
            page.Rows.Select(row => row.Shown["who"]));
        Assert.Equal(new object?[] { 6L, 7L, 8L, 9L, 10L, 4L, 5L, 1L, 2L, 3L }, Of(page, "id"));
        Assert.Equal(new object?[] { 3L, 3L, 3L, 3L, 3L, 2L, 2L, 1L, 1L, 1L }, Of(page, "who"));
        Assert.Equal(["id", "who"], page.Columns.Select(column => column.Id));

        // Rows that are grouped by a thing are told apart by its key and show what stands for it.
        await Semantic.SaveAsync(CallFixture.Calls with
        {
            PopulationSegmentFields =
            [
                .. CallFixture.Calls.PopulationSegmentFields,
                new() { Id = "callee", Target = "person", Expression = CallFixture.Field("person") },
            ],
        });
        var byPerson = await PageAsync(
            """
            {
              "root": {
                "id": "people", "kind": "aggregate", "source": { "population": "calls" },
                "segments": [{ "id": "callee", "segment": "callee" }],
                "attributes": [{ "id": "calls", "attribute": "total-calls" }],
                "sorts": [{ "output": "callee" }]
              }
            }
            """);
        Assert.True(byPerson.IsRead, byPerson.Failure?.Message);
        Assert.Equal(new object?[] { "Person of MA", "Person of NH", "Person of ON" }, byPerson.Rows.Select(row => row.Shown["callee"]));
        Assert.Equal(new object?[] { 1L, 2L, 3L }, Of(byPerson, "callee"));
        Assert.Equal(new object?[] { 3L, 2L, 5L }, Of(byPerson, "calls"));

        // What stands for a person is a field that is not read: the rows show the key, the page says why, and all of it is still read.
        await Semantic.SaveAsync(PersonShownBy("nickname", new EntityAttributeField { Id = "nickname", Kind = ValueKind.Text }));
        var keyed = await PageAsync(calls);
        Assert.True(keyed.IsRead, keyed.Failure?.Message);
        var notShown = Assert.Single(keyed.Representations);
        Assert.Equal(("who", "person", "nickname"), (notShown.Output, notShown.Entity, notShown.Field));
        Assert.Null(notShown.Kind);
        Assert.StartsWith("Field 'nickname' of entity 'person' is not read from the dataset of population 'people'.", notShown.NotShown);
        Assert.All(keyed.Rows, row => Assert.Empty(row.Shown));
        Assert.Equal(new object?[] { 3L, 3L, 3L, 3L, 3L, 2L, 2L, 1L, 1L, 1L }, Of(keyed, "who"));

        // What stands for a person is what tells it apart already: nothing is added.
        await Semantic.SaveAsync(PersonShownBy("id"));
        var byKey = await PageAsync(calls);
        Assert.True(byKey.IsRead, byKey.Failure?.Message);
        Assert.Empty(byKey.Representations);
    }

    private static IReadOnlyList<IReadOnlyDictionary<string, JsonElement>> FixtureRows(string node)
    {
        using var rows = JsonDocument.Parse(Fixture("calls-by-country.rows.json"));
        return rows.RootElement.GetProperty(node).EnumerateArray()
            .Select(row => (IReadOnlyDictionary<string, JsonElement>)row.EnumerateObject().ToDictionary(each => each.Name, each => each.Value.Clone()))
            .ToArray();
    }

    /// <summary>A ratio as the fixture writes it: to four decimal places. The page keeps all ten.</summary>
    private static decimal? ToFour(object? ratio) => ratio is null ? null : Math.Round((decimal)ratio, 4, MidpointRounding.AwayFromZero);

    /// <summary>Calls by country, the countries alone, with what is given as the rest of the root.</summary>
    private static string Countries(string rest = "") =>
        $$"""
        {
          "root": {
            "id": "countries", "kind": "aggregate", "source": { "population": "calls" },
            "segments": [{ "id": "label", "segment": "country" }],
            "attributes": [{ "id": "calls", "attribute": "total-calls" }],
            "calculations": [
              { "id": "hot", "measure": { "attribute": "total-calls", "scope": "current", "filter": "equals(status, \"hot\")" } },
              { "id": "hot-rate", "divide": [{ "attribute": "total-calls", "scope": "current", "filter": "equals(status, \"hot\")" }, { "attribute": "total-calls", "scope": "current" }] }
            ]{{rest}}
          }
        }
        """;

    [Fact]
    public async Task TheCountriesOfTheFixtureAreCountedWithTheirHotLeadsAndTheRateOfThem()
    {
        await SeedAsync();

        var page = await PageAsync(Fixture("calls-by-country.query.json"));

        Assert.True(page.IsRead, page.Failure?.Message);
        Assert.Equal(["label", "calls", "hot", "hot-rate"], page.Columns.Select(column => column.Id));

        // The numbers are the ones the fixture keeps, which a test of the core works out again from the calls.
        var expected = FixtureRows("countries");
        Assert.Equal(expected.Select(row => row["label"].GetString()), page.Rows.Select(row => row.Values["label"]));
        Assert.Equal(expected.Select(row => (object?)row["calls"].GetInt64()), page.Rows.Select(row => row.Values["calls"]));
        Assert.Equal(expected.Select(row => (object?)row["hot"].GetInt64()), page.Rows.Select(row => row.Values["hot"]));
        Assert.Equal(expected.Select(row => (decimal?)row["hot-rate"].GetDecimal()), page.Rows.Select(row => ToFour(row.Values["hot-rate"])));
        Assert.Equal<object?[]>([["CA", 5L, 1L, 0.2m], ["US", 5L, 3L, 0.6m]], Shown(page, "label", "calls", "hot", "hot-rate"));

        // A rate is exact, to ten places, and is written so on either engine.
        Assert.Equal(["0.2000000000", "0.6000000000"], page.Rows.Select(row => ((decimal)row.Values["hot-rate"]!).ToString(System.Globalization.CultureInfo.InvariantCulture)));

        // A row is told by the value of its segment, and opens into the states, which are read when they are asked for.
        Assert.Equal(new object?[] { "CA", "US" }, page.Rows.Select(row => Assert.Single(row.Identity).Value));
        Assert.All(page.Rows, row => Assert.Equal("country", Assert.Single(row.Identity).Key));
        Assert.Equal([new QueryPageChild("states", QueryChildScope.ParentMembers, null)], page.Children);
        Assert.False(page.HasMore);
    }

    [Fact]
    public async Task ACountryWithNoHotLeadKeepsItsRowAndCallsToNobodyAreARowOfTheirOwn()
    {
        var data = await SeedAsync();

        // A country whose calls are all cold, a call to nobody, and a call to someone who is not among the people.
        await InsertAsync(data.PeopleTable, ["party_key", "full_name", "nation", "region"], [50, "Person of JAL", "MX", "JAL"]);
        await InsertAsync(
            data.Calls,
            ["contact_key", "outcome", "seconds", "made_on", "callee_ref"],
            [31L, "cold", 1m, new DateOnly(2026, 3, 11), 50],
            [32L, "cold", 1m, new DateOnly(2026, 3, 12), 50],
            [33L, "hot", 1m, new DateOnly(2026, 3, 13), null],
            [34L, "cold", 1m, new DateOnly(2026, 3, 14), 99]);

        var page = await PageAsync(Countries());

        // None of Mexico's calls is hot: it has a row all the same, with none and a rate of zero. Calls that lead
        // to no person have no country, and are one row, which comes last.
        Assert.True(page.IsRead, page.Failure?.Message);
        Assert.Equal<object?[]>(
            [["CA", 5L, 1L, 0.2m], ["MX", 2L, 0L, 0m], ["US", 5L, 3L, 0.6m], [null, 2L, 1L, 0.5m]],
            Shown(page, "label", "calls", "hot", "hot-rate"));
        Assert.Null(page.Rows[3].Identity["country"]);

        // Ordered by the rate, the largest first, then as the rows are told apart, and a page at a time.
        var byRate = Countries(""", "sorts": [{ "output": "hot-rate", "direction": "descending" }]""");
        var first = await PageAsync(byRate, limit: 3);
        var second = await PageAsync(byRate, limit: 3, offset: 3);
        Assert.Equal(new object?[] { "US", null, "CA" }, Of(first, "label"));
        Assert.True(first.HasMore);
        Assert.Equal(new object?[] { "MX" }, Of(second, "label"));
        Assert.False(second.HasMore);

        // A node's own filter narrows the rows that are grouped, and with them what every measure counts.
        var cold = await PageAsync(Countries(""", "filter": "equals(status, \"cold\")" """));
        Assert.Equal<object?[]>(
            [["CA", 4L, 0L, 0m], ["MX", 2L, 0L, 0m], ["US", 2L, 0L, 0m], [null, 1L, 0L, 0m]], Shown(cold, "label", "calls", "hot", "hot-rate"));
    }

    [Fact]
    public async Task WhatTheApplicationRequiresHoldsForEveryMeasureOfARow()
    {
        await SeedAsync();
        var fromTheFifth = Condition(
            "since", "call",
            CallFixture.Apply("greater-than-or-equals", CallFixture.Field("placed-on"), CallFixture.Value(ValueKind.Date, "2026-03-05")));

        // Calls 5 to 10 are left: one in the States, which is hot, and five in Canada, of which one is.
        var restricted = await PageAsync(Countries(), new() { Restrictions = [fromTheFifth] });

        // The count, the count of hot leads, and both sides of the rate are all of the calls that are left.
        Assert.True(restricted.IsRead, restricted.Failure?.Message);
        Assert.Equal<object?[]>([["CA", 5L, 1L, 0.2m], ["US", 1L, 1L, 1m]], Shown(restricted, "label", "calls", "hot", "hot-rate"));

        // A restriction that leaves a country no call leaves it no row.
        var inCanada = await PageAsync(Countries(), new() { Restrictions = [Condition("region", "call", CountryIs("CA"))] });
        Assert.Equal<object?[]>([["CA", 5L, 1L, 0.2m]], Shown(inCanada, "label", "calls", "hot", "hot-rate"));
    }

    [Fact]
    public async Task CountriesThatDifferOnlyInCapitalsOrSpacesAtTheEndAreFourRowsAndEachIsOnOnePage()
    {
        var data = await SeedAsync();
        await InsertAsync(
            data.PeopleTable,
            ["party_key", "full_name", "nation", "region"],
            [61, "One", "MA", "x"], [62, "Two", "MA ", "x"], [63, "Three", "MA  ", "x"], [64, "Four", "ma", "x"]);
        await InsertAsync(
            data.Calls,
            ["contact_key", "outcome", "seconds", "made_on", "callee_ref"],
            [41L, "hot", 1m, new DateOnly(2026, 4, 1), 61],
            [42L, "hot", 1m, new DateOnly(2026, 4, 2), 62],
            [43L, "cold", 1m, new DateOnly(2026, 4, 3), 63],
            [44L, "cold", 1m, new DateOnly(2026, 4, 4), 64],
            [45L, "cold", 1m, new DateOnly(2026, 4, 5), 61]);
        async Task<(object? Label, object? Calls)[]> PagedAsync(string direction)
        {
            var seen = new List<(object?, object?)>();
            for (var offset = 0; ; offset++)
            {
                var one = await PageAsync(Countries($$""", "sorts": [{ "output": "label", "direction": "{{direction}}" }]"""), limit: 1, offset: offset);
                Assert.True(one.IsRead, one.Failure?.Message);
                seen.AddRange(one.Rows.Select(row => (row.Values["label"], row.Values["calls"])));
                if (!one.HasMore)
                {
                    return [.. seen];
                }
            }
        }

        // Each country is a row as it is written, and is given once whichever way the order goes.
        Assert.Equal(
            (IEnumerable<(object?, object?)>)[("CA", 5L), ("MA", 2L), ("MA ", 1L), ("MA  ", 1L), ("US", 5L), ("ma", 1L)], await PagedAsync("ascending"));
        Assert.Equal(
            (IEnumerable<(object?, object?)>)[("ma", 1L), ("US", 5L), ("MA  ", 1L), ("MA ", 1L), ("MA", 2L), ("CA", 5L)], await PagedAsync("descending"));
    }

    [Fact]
    public async Task ASumTheSmallestTheLargestAndADivisionOfSumsAreWorkedOutExactlyAndANumberThatDoesNotFitIsSaid()
    {
        // The seconds are in a column wide enough for a number an exact division does not take.
        var data = await SeedAsync("contact_key bigint NOT NULL PRIMARY KEY, outcome varchar(20), seconds decimal(30, 2), made_on date, callee_ref int");
        await Semantic.SaveAsync(CallFixture.PlainCalls with
        {
            PopulationSegmentFields = CallFixture.Calls.PopulationSegmentFields,
            PopulationAttributeFields =
            [
                .. CallFixture.Calls.PopulationAttributeFields,
                new() { Id = "total-duration", Kind = ValueKind.Number, Expression = CallFixture.Members("sum", CallFixture.Field("duration")) },
                new() { Id = "longest", Kind = ValueKind.Number, Expression = CallFixture.Members("maximum", CallFixture.Field("duration")) },
                new() { Id = "first-placed", Kind = ValueKind.Date, Expression = CallFixture.Members("minimum", CallFixture.Field("placed-on")) },
            ],
        });
        const string lengths =
            """
            {
              "root": {
                "id": "countries", "kind": "aggregate", "source": { "population": "calls" },
                "segments": [{ "id": "label", "segment": "country" }],
                "attributes": [
                  { "id": "seconds", "attribute": "total-duration" }, { "id": "longest", "attribute": "longest" },
                  { "id": "first", "attribute": "first-placed" }
                ],
                "calculations": [
                  { "id": "hot-seconds", "measure": { "attribute": "total-duration", "scope": "current", "filter": "equals(status, \"hot\")" } },
                  { "id": "seconds-a-call", "divide": [{ "attribute": "total-duration", "scope": "current" }, { "attribute": "total-calls", "scope": "current" }] }
                ]
              }
            }
            """;

        var page = await PageAsync(lengths);

        // A call of the fixture lasts ten seconds for each of its ID: calls 1 to 5 are to the States, 6 to 10 to Canada.
        Assert.True(page.IsRead, page.Failure?.Message);
        Assert.Equal<object?[]>(
            [
                ["CA", 400.00m, 100.00m, new DateOnly(2026, 3, 6), 60.00m, 80m],
                ["US", 150.00m, 50.00m, new DateOnly(2026, 3, 1), 100.00m, 30m],
            ],
            Shown(page, "label", "seconds", "longest", "first", "hot-seconds", "seconds-a-call"));
        Assert.Equal("80.0000000000", ((decimal)page.Rows[0].Values["seconds-a-call"]!).ToString(System.Globalization.CultureInfo.InvariantCulture));

        // One call far longer than any is: its country's seconds no longer divide exactly, and the page says so and gives nothing.
        await InsertAsync(
            data.Calls, ["contact_key", "outcome", "seconds", "made_on", "callee_ref"], [51L, "cold", 10000000000000000m, new DateOnly(2026, 5, 1), 1]);
        var tooLarge = await PageAsync(lengths);
        Assert.False(tooLarge.IsRead);
        Assert.Empty(tooLarge.Rows);
        Assert.Equal(QueryPageFailureCode.NumberOutOfRange, tooLarge.Failure!.Code);
        Assert.Contains("'seconds', 'hot-seconds', 'seconds-a-call'", tooLarge.Failure.Message);
    }

    // One row for all members, and what is worked out over all rows

    /// <summary>The calls by state at the root, each with its share of all calls, with what is given as the rest of the root.</summary>
    private static string States(string rest = "") =>
        $$"""
        {
          "root": {
            "id": "states", "kind": "aggregate", "source": { "population": "calls" },
            "segments": [{ "id": "label", "segment": "state" }],
            "attributes": [{ "id": "calls", "attribute": "total-calls" }],
            "calculations": [
              { "id": "share-of-total", "divide": [{ "attribute": "total-calls", "scope": "current" }, { "attribute": "total-calls", "scope": "total" }] },
              { "id": "all", "measure": { "attribute": "total-calls", "scope": "total" } },
              { "id": "share-of-hot", "divide": [
                  { "attribute": "total-calls", "scope": "current", "filter": "equals(status, \"hot\")" },
                  { "attribute": "total-calls", "scope": "total", "filter": "equals(status, \"hot\")" }] }
            ]{{rest}}
          }
        }
        """;

    [Fact]
    public async Task AllCallsAreOneRowWithTheirCountTheirHotLeadsTheRateAndTheAverageAlsoWhereThereAreNone()
    {
        await SeedAsync();
        const string all =
            """
            {
              "root": {
                "id": "all", "kind": "aggregate", "source": { "population": "calls" },
                "attributes": [{ "id": "calls", "attribute": "total-calls" }, { "id": "length", "attribute": "average-duration" }],
                "calculations": [
                  { "id": "hot", "measure": { "attribute": "total-calls", "scope": "current", "filter": "equals(status, \"hot\")" } },
                  { "id": "hot-rate", "divide": [{ "attribute": "total-calls", "scope": "current", "filter": "equals(status, \"hot\")" }, { "attribute": "total-calls", "scope": "current" }] }
                ]
              }
            }
            """;

        var page = await PageAsync(all);

        // The numbers the fixture keeps for all calls. A call lasts ten seconds for each of its ID, so 55 on average.
        Assert.True(page.IsRead, page.Failure?.Message);
        using (var rows = JsonDocument.Parse(Fixture("calls-by-country.rows.json")))
        {
            var expected = rows.RootElement.GetProperty("all");
            var row = Assert.Single(page.Rows);
            Assert.Equal(expected.GetProperty("calls").GetInt64(), row.Values["calls"]);
            Assert.Equal(expected.GetProperty("hot").GetInt64(), row.Values["hot"]);
            Assert.Equal(expected.GetProperty("hot-rate").GetDecimal(), ToFour(row.Values["hot-rate"]));
            Assert.Equal<object?[]>([[10L, 55m, 4L, 0.4m]], Shown(page, "calls", "length", "hot", "hot-rate"));

            // One row is told apart by nothing: there is no other.
            Assert.Empty(row.Identity);
        }

        Assert.False(page.HasMore);
        Assert.Empty((await PageAsync(all, offset: 1)).Rows);

        // Where no call is left there is still the one row: none of them, none hot, and no rate and no average to give.
        var none = await PageAsync(all, new() { Restrictions = [Condition("nowhere", "call", CountryIs("Atlantis"))] });
        Assert.True(none.IsRead, none.Failure?.Message);
        Assert.Equal<object?[]>([[0L, null, 0L, null]], Shown(none, "calls", "length", "hot", "hot-rate"));
    }

    [Fact]
    public async Task ARowsShareOfAllRowsIsSetAgainstACountOfItsOwnWhichKeepsEveryFilterAndEveryRestriction()
    {
        var data = await SeedAsync();

        var page = await PageAsync(States());

        // Three of the ten calls are to Massachusetts, and one of the four hot ones.
        Assert.True(page.IsRead, page.Failure?.Message);
        Assert.Equal<object?[]>(
            [["MA", 3L, 0.3m, 10L, 0.25m], ["NH", 2L, 0.2m, 10L, 0.5m], ["ON", 5L, 0.5m, 10L, 0.25m]],
            Shown(page, "label", "calls", "share-of-total", "all", "share-of-hot"));

        // With the person's filter on the States, all rows are the calls there: Massachusetts has three of five.
        var inTheStates = new QueryContext { Filters = [Condition("where", "call", CountryIs("US"))] };
        Assert.Equal<object?[]>(
            [["MA", 3L, 0.6m, 5L], ["NH", 2L, 0.4m, 5L]], Shown(await PageAsync(States(), inTheStates), "label", "calls", "share-of-total", "all"));

        // The node's own filter is kept by what is worked out over all rows: filtered to Massachusetts, it is all of them.
        var onlyMassachusetts = States(""", "filter": "equals(person.state, \"MA\")" """);
        Assert.Equal<object?[]>([["MA", 3L, 1m, 3L]], Shown(await PageAsync(onlyMassachusetts), "label", "calls", "share-of-total", "all"));
        Assert.Equal<object?[]>(
            [["MA", 3L, 1m, 3L]], Shown(await PageAsync(onlyMassachusetts, inTheStates), "label", "calls", "share-of-total", "all"));

        // What the application requires holds for what is worked out over all rows as it does for each row.
        var fromTheFifth = Condition(
            "since", "call",
            CallFixture.Apply("greater-than-or-equals", CallFixture.Field("placed-on"), CallFixture.Value(ValueKind.Date, "2026-03-05")));
        Assert.Equal<object?[]>(
            [["NH", 1L, 0.1666666667m, 6L, 0.5m], ["ON", 5L, 0.8333333333m, 6L, 0.5m]],
            Shown(await PageAsync(States(), new() { Restrictions = [fromTheFifth] }), "label", "calls", "share-of-total", "all", "share-of-hot"));

        // The rows of a page are cut after everything is worked out: one state at a time, the shares are what they were.
        var second = await PageAsync(States(), limit: 1, offset: 1);
        Assert.Equal<object?[]>([["NH", 2L, 0.2m, 10L, 0.5m]], Shown(second, "label", "calls", "share-of-total", "all", "share-of-hot"));
        Assert.True(second.HasMore);

        AssertStatement("state-shares", await StatementAsync(data, States(), inTheStates));
    }

    [Fact]
    public async Task AnAverageIsWorkedOutFromTheCallsThemselvesWhateverItIsOverAndNeverFromOtherAverages()
    {
        var data = await SeedAsync();

        // A sixth call to Canada, far longer than the others, and a call to the States whose length is not known.
        await InsertAsync(
            data.Calls,
            ["contact_key", "outcome", "seconds", "made_on", "callee_ref"],
            [11L, "cold", 200m, new DateOnly(2026, 3, 11), 3],
            [12L, "cold", null, new DateOnly(2026, 3, 12), 1]);

        var page = await PageAsync(
            """
            {
              "root": {
                "id": "countries", "kind": "aggregate", "source": { "population": "calls" },
                "segments": [{ "id": "label", "segment": "country" }],
                "attributes": [{ "id": "calls", "attribute": "total-calls" }, { "id": "length", "attribute": "average-duration" }],
                "calculations": [
                  { "id": "hot-length", "measure": { "attribute": "average-duration", "scope": "current", "filter": "equals(status, \"hot\")" } },
                  { "id": "overall", "measure": { "attribute": "average-duration", "scope": "total" } },
                  { "id": "against-overall", "divide": [{ "attribute": "average-duration", "scope": "current" }, { "attribute": "average-duration", "scope": "total" }] }
                ]
              }
            }
            """);

        // Canada: six calls of 600 seconds. The States: six calls, five of them of a known length, 150 seconds in all.
        // Over all rows: eleven calls of a known length, 750 seconds, so 68.18 and not the 65 that the two averages average to.
        Assert.True(page.IsRead, page.Failure?.Message);
        Assert.Equal<object?[]>(
            [["CA", 6L, 100m, 60m, 68.1818181818m, 1.4666666667m], ["US", 6L, 30m, 33.3333333333m, 68.1818181818m, 0.44m]],
            Shown(page, "label", "calls", "length", "hot-length", "overall", "against-overall"));
        Assert.Equal("100.0000000000", ((decimal)page.Rows[0].Values["length"]!).ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    // The rows under a row

    /// <summary>A row of a page as the row a page below is asked under.</summary>
    [Fact]
    public async Task TheStatesUnderACountryAndTheCallsUnderAStateAreReadWhenTheirRowIsOpenedAndAreWhatTheFixtureKeeps()
    {
        var data = await SeedAsync();
        var query = Fixture("calls-by-country.query.json");
        var countries = await PageAsync(query);
        var expected = FixtureRows("states");

        foreach (var country in new[] { "US", "CA" })
        {
            // The row is opened by what told it apart on the page above, with that page's mark.
            var states = await OpenAsync(query, "states", [Row(countries, country)], version: countries.Version);

            Assert.True(states.IsRead, states.Failure?.Message);
            Assert.Equal(["label", "calls", "hot", "hot-rate", "share-of-parent"], states.Columns.Select(column => column.Id));
            var kept = expected.Where(row => row["under"].GetString() == country).ToArray();
            Assert.Equal(kept.Select(row => row["label"].GetString()), states.Rows.Select(row => row.Values["label"]));
            Assert.Equal(kept.Select(row => (object?)row["calls"].GetInt64()), states.Rows.Select(row => row.Values["calls"]));
            Assert.Equal(kept.Select(row => (object?)row["hot"].GetInt64()), states.Rows.Select(row => row.Values["hot"]));
            Assert.Equal(kept.Select(row => (decimal?)row["hot-rate"].GetDecimal()), states.Rows.Select(row => ToFour(row.Values["hot-rate"])));
            Assert.Equal(kept.Select(row => (decimal?)row["share-of-parent"].GetDecimal()), states.Rows.Select(row => ToFour(row.Values["share-of-parent"])));
            Assert.Equal(countries.Version, states.Version);
            Assert.Equal([new QueryPageChild("calls", QueryChildScope.ParentMembers, null)], states.Children);
        }

        var underTheStates = await OpenAsync(query, "states", [Row(countries, "US")]);
        Assert.Equal<object?[]>(
            [["MA", 3L, 1L, 0.3333333333m, 0.6m], ["NH", 2L, 2L, 1m, 0.4m]], Shown(underTheStates, "label", "calls", "hot", "hot-rate", "share-of-parent"));

        // One state at a time: what a state is a share of is the country, whichever page the state is on.
        var second = await OpenAsync(query, "states", [Row(countries, "US")], limit: 1, offset: 1);
        Assert.Equal<object?[]>([["NH", 2L, 2L, 1m, 0.4m]], Shown(second, "label", "calls", "hot", "hot-rate", "share-of-parent"));
        Assert.False(second.HasMore);

        // The calls of Massachusetts in the States, each with the person called and its status.
        var calls = await OpenAsync(query, "calls", [Row(countries, "US"), Row(underTheStates, "MA")], version: underTheStates.Version);
        Assert.True(calls.IsRead, calls.Failure?.Message);
        Assert.Equal<object?[]>(
            [[1L, "Person of MA", "hot"], [2L, "Person of MA", "cold"], [3L, "Person of MA", "cold"]], Shown(calls, "call-id", "person", "status"));
        Assert.Empty(calls.Children);

        // A state of the same name in another country is another row: opened under Canada, it has Canada's calls.
        await InsertAsync(data.PeopleTable, ["party_key", "full_name", "nation", "region"], [70, "Person of the other MA", "CA", "MA"]);
        await InsertAsync(
            data.Calls, ["contact_key", "outcome", "seconds", "made_on", "callee_ref"], [71L, "hot", 1m, new DateOnly(2026, 4, 1), 70]);
        var canadian = await OpenAsync(query, "calls", [Row("countries", "country", "CA"), Row("states", "state", "MA")]);
        Assert.Equal(new object?[] { 71L }, Of(canadian, "call-id"));
        Assert.Equal(new object?[] { 1L, 2L, 3L }, Of(await OpenAsync(query, "calls", [Row("countries", "country", "US"), Row("states", "state", "MA")]), "call-id"));

        // Calls that lead to no person have no country and no state: their rows are opened with nothing.
        await InsertAsync(
            data.Calls, ["contact_key", "outcome", "seconds", "made_on", "callee_ref"], [72L, "cold", 1m, new DateOnly(2026, 4, 2), null]);
        var nowhere = await OpenAsync(query, "states", [Row("countries", "country", null)]);
        Assert.Equal<object?[]>([[null, 1L, 0L, 0m, 1m]], Shown(nowhere, "label", "calls", "hot", "hot-rate", "share-of-parent"));
        Assert.Equal(
            new object?[] { 72L }, Of(await OpenAsync(query, "calls", [Row("countries", "country", null), Row("states", "state", null)]), "call-id"));

        AssertStatement("states-under-country", await StatementAsync(data, query, null, "states", Row("countries", "country", "US")));
        AssertStatement(
            "calls-under-state", await StatementAsync(data, query, null, "calls", Row("countries", "country", "US"), Row("states", "state", "MA")));
    }

    [Fact]
    public async Task ANodesOwnFilterIsLeftOutOfWhatItsRowsAreAShareOfAboveAndKeptInWhatTheyAreAShareOfOverAll()
    {
        await SeedAsync();
        const string filtered =
            """
            {
              "root": {
                "id": "countries", "kind": "aggregate", "source": { "population": "calls" },
                "segments": [{ "id": "label", "segment": "country" }],
                "children": [{ "scope": "parentMembers", "node": {
                  "id": "states", "kind": "aggregate", "source": { "population": "calls" },
                  "filter": "equals(person.state, \"MA\")",
                  "segments": [{ "id": "label", "segment": "state" }],
                  "attributes": [{ "id": "calls", "attribute": "total-calls" }],
                  "calculations": [
                    { "id": "share-of-parent", "divide": [{ "attribute": "total-calls", "scope": "current" }, { "attribute": "total-calls", "scope": "parent" }] },
                    { "id": "share-of-total", "divide": [{ "attribute": "total-calls", "scope": "current" }, { "attribute": "total-calls", "scope": "total" }] },
                    { "id": "of-the-country", "measure": { "attribute": "total-calls", "scope": "parent" } }
                  ] } }]
              }
            }
            """;

        var states = await OpenAsync(filtered, "states", [Row("countries", "country", "US")]);

        // Only Massachusetts is left of the States. It is still three of the country's five calls,
        // and it is all of what the node has over all rows, which keeps the node's filter.
        Assert.True(states.IsRead, states.Failure?.Message);
        Assert.Equal<object?[]>([["MA", 3L, 0.6m, 1m, 5L]], Shown(states, "label", "calls", "share-of-parent", "share-of-total", "of-the-country"));

        // A country none of whose states is left by the filter has a page with no rows, which was read: the country is there.
        var none = await OpenAsync(filtered, "states", [Row("countries", "country", "CA")]);
        Assert.True(none.IsRead, none.Failure?.Message);
        Assert.Empty(none.Rows);
    }

    [Fact]
    public async Task ARowAboveThatIsNotThereForWhoeverAsksIsSaidAndIsAnotherThingThanAPageWithNoRows()
    {
        var data = await SeedAsync();
        var query = Fixture("calls-by-country.query.json");
        var countries = await PageAsync(query);

        // A country that was never there. Knowing how a row is told apart is not enough to read under it.
        var forged = await OpenAsync(query, "states", [Row("countries", "country", "ZZ")]);
        Assert.False(forged.IsRead);
        Assert.Empty(forged.Rows);
        Assert.Equal(QueryPageFailureCode.PathNotFound, forged.Failure!.Code);
        Assert.Contains("node 'countries'", forged.Failure.Message);

        // A country that is there, and that the application does not let this caller read: the same is said, and no more.
        var onlyCanada = new QueryContext { Restrictions = [Condition("region", "call", CountryIs("CA"))] };
        var outside = await OpenAsync(query, "states", [Row("countries", "country", "US")], onlyCanada);
        Assert.Equal(QueryPageFailureCode.PathNotFound, outside.Failure?.Code);
        Assert.Equal(forged.Failure.Message, outside.Failure!.Message);
        Assert.Equal(new object?[] { "ON" }, Of(await OpenAsync(query, "states", [Row("countries", "country", "CA")], onlyCanada), "label"));

        // Deeper down, the row directly above is what is asked about: a state that is not in that country.
        var misplaced = await OpenAsync(query, "calls", [Row("countries", "country", "CA"), Row("states", "state", "NH")]);
        Assert.Equal(QueryPageFailureCode.PathNotFound, misplaced.Failure?.Code);
        Assert.Contains("node 'states'", misplaced.Failure!.Message);
        Assert.Equal(QueryPageFailureCode.PathNotFound, (await OpenAsync(query, "calls", [Row("countries", "country", "ZZ"), Row("states", "state", "MA")])).Failure?.Code);

        // A page asked for with the mark of the page above is told when what that page was read from has changed:
        // here the person set a filter in between.
        var since = new QueryContext
        {
            Filters =
            [
                Condition("since", "call", CallFixture.Apply("greater-than-or-equals", CallFixture.Field("placed-on"), CallFixture.Value(ValueKind.Date, "2026-03-02"))),
            ],
        };
        var stale = await OpenAsync(query, "states", [Row(countries, "US")], since, countries.Version);
        Assert.Equal(QueryPageFailureCode.StaleRequest, stale.Failure?.Code);
        Assert.Empty(stale.Rows);
        Assert.NotEqual(countries.Version, stale.Version);

        // Read again under the filter, the pages have one mark, and the page below is read with it.
        var again = await PageAsync(query, since);
        Assert.Equal(stale.Version, again.Version);
        Assert.Equal(new object?[] { "MA", "NH" }, Of(await OpenAsync(query, "states", [Row(again, "US")], since, again.Version), "label"));

        // A row that a load took away between two pages is no longer there to read under.
        var underTheStates = await OpenAsync(query, "states", [Row(countries, "US")], version: countries.Version);
        await Engine.RunSqlAsync(Controller, $"DELETE FROM {data.Calls.Schema}.{data.Calls.Name} WHERE contact_key IN (4, 5)");
        var gone = await OpenAsync(query, "calls", [Row(countries, "US"), Row(underTheStates, "NH")], version: underTheStates.Version);
        Assert.Equal(QueryPageFailureCode.PathNotFound, gone.Failure?.Code);
        Assert.Equal(new object?[] { "MA" }, Of(await OpenAsync(query, "states", [Row(countries, "US")], version: countries.Version), "label"));
    }

    [Fact]
    public async Task ARowToldByTwoValuesIsOpenedByBothAndBothAreComparedAsTheyAreWritten()
    {
        // A line of an order is told by the order's number and its own: neither alone tells a line.
        await Semantic.SaveAsync(new Population
        {
            SingularId = "order-line",
            PluralId = "order-lines",
            EntityAttributeFields =
            [
                new() { Id = "order-number", Kind = ValueKind.Text }, new() { Id = "line-number", Kind = ValueKind.Integer },
                new() { Id = "amount", Kind = ValueKind.Number },
            ],
            KeyFields = ["order-number", "line-number"],
            PopulationAttributeFields = [new() { Id = "total", Kind = ValueKind.Number, Expression = CallFixture.Members("sum", CallFixture.Field("amount")) }],
        });
        var lines = new SqlObjectName("reference", Unique("line"));
        await Engine.RunSqlAsync(
            Controller, $"CREATE TABLE reference.{lines.Name} (doc varchar(10) NOT NULL, pos int NOT NULL, net decimal(12, 2), PRIMARY KEY (doc, pos))");
        await Engine.RunSqlAsync(Controller, $"GRANT SELECT ON reference.{lines.Name} TO abcdw_consumer");
        await InsertAsync(lines, ["doc", "pos", "net"], ["A", 1, 10.00m], ["A", 2, 20.00m], ["B", 1, 5.00m]);
        await Semantic.SaveAsync(Mapped("order-lines", lines, ("order-number", "doc"), ("line-number", "pos"), ("amount", "net")));
        const string query =
            """
            {
              "root": {
                "id": "lines", "kind": "members", "source": { "population": "order-lines" }, "fields": [{ "id": "amount", "path": "amount" }],
                "children": [{ "scope": "parentMembers", "node": {
                    "id": "of-the-line", "kind": "aggregate", "source": { "population": "order-lines" }, "attributes": [{ "id": "total", "attribute": "total" }] } }]
              }
            }
            """;

        // Both parts tell a row, in the order of the key, and neither is shown.
        var page = await PageAsync(query);
        Assert.True(page.IsRead, page.Failure?.Message);
        Assert.Equal(
            [("A", 1L), ("A", 2L), ("B", 1L)], page.Rows.Select(row => ((string)row.Identity["order-number"]!, (long)row.Identity["line-number"]!)));
        Assert.All(page.Rows, row => Assert.Equal(["amount"], row.Values.Keys));

        // A line is opened by both, and what is under it is of that line alone.
        QueryRowKey Line(string order, long line) =>
            new("lines", new Dictionary<string, object?> { ["order-number"] = order, ["line-number"] = line });
        Assert.Equal(new object?[] { 20.00m }, Of(await OpenAsync(query, "of-the-line", [Line("A", 2)], version: page.Version), "total"));

        // A pair that tells no line is no row to open, also where each part is one some line has, and where
        // the order's number differs from one only in a capital or in a space at the end.
        Assert.Equal(QueryPageFailureCode.PathNotFound, (await OpenAsync(query, "of-the-line", [Line("B", 2)])).Failure?.Code);
        Assert.Equal(QueryPageFailureCode.PathNotFound, (await OpenAsync(query, "of-the-line", [Line("a", 2)])).Failure?.Code);
        Assert.Equal(QueryPageFailureCode.PathNotFound, (await OpenAsync(query, "of-the-line", [Line("A ", 1)])).Failure?.Code);

        // A row given with one part only is not a row of the node at all.
        var half = await OpenAsync(query, "of-the-line", [Row("lines", "order-number", "A")]);
        Assert.Equal(QueryPageFailureCode.InvalidPath, half.Failure?.Code);
    }

    // What a thing leads to

    /// <summary>Customers and their orders, each in a table with a key, and the two populations mapped to them.</summary>
    private async Task<(SqlObjectName Customers, SqlObjectName Orders)> SeedShopAsync()
    {
        await Semantic.SaveAsync(new Population
        {
            SingularId = "customer",
            PluralId = "customers",
            EntityAttributeFields = [new() { Id = "id", Kind = ValueKind.Integer }, new() { Id = "name", Kind = ValueKind.Text }],
            KeyFields = ["id"],
        });
        await Semantic.SaveAsync(new Population
        {
            SingularId = "order",
            PluralId = "orders",
            EntityAttributeFields =
            [
                new() { Id = "id", Kind = ValueKind.Integer }, new() { Id = "status", Kind = ValueKind.Text }, new() { Id = "amount", Kind = ValueKind.Number },
            ],
            EntityRelationFields = [new() { Id = "customer", Target = "customer" }],
            KeyFields = ["id"],
            PopulationSegmentFields = [new() { Id = "status", Kind = ValueKind.Text, Expression = CallFixture.Field("status") }],
            PopulationAttributeFields =
            [
                new() { Id = "order-count", Kind = ValueKind.Integer, Expression = CallFixture.Members("count") },
                new() { Id = "total-amount", Kind = ValueKind.Number, Expression = CallFixture.Members("sum", CallFixture.Field("amount")) },
            ],
        });
        await Semantic.SaveAsync(new Population
        {
            SingularId = "customer",
            PluralId = "customers",
            EntityAttributeFields = [new() { Id = "id", Kind = ValueKind.Integer }, new() { Id = "name", Kind = ValueKind.Text }],
            EntityPopulationFields = [new() { Id = "orders", Target = "orders", Relation = "customer" }],
            KeyFields = ["id"],
        });

        var customers = new SqlObjectName("reference", Unique("account"));
        var orders = new SqlObjectName("reference", Unique("sale"));
        await Engine.RunSqlAsync(Controller, $"CREATE TABLE reference.{customers.Name} (account_no int NOT NULL PRIMARY KEY, title varchar(40))");
        await Engine.RunSqlAsync(
            Controller, $"CREATE TABLE reference.{orders.Name} (sale_key int NOT NULL PRIMARY KEY, state varchar(10), net decimal(12, 2), account_ref int)");
        await Engine.RunSqlAsync(Controller, $"GRANT SELECT ON reference.{customers.Name} TO abcdw_consumer");
        await Engine.RunSqlAsync(Controller, $"GRANT SELECT ON reference.{orders.Name} TO abcdw_consumer");
        await InsertAsync(customers, ["account_no", "title"], [1, "Ada"], [2, "Grace"], [3, "Edsger"]);
        await InsertAsync(
            orders,
            ["sale_key", "state", "net", "account_ref"],
            [101, "open", 10.00m, 1], [102, "open", 20.00m, 1], [103, "shipped", 20.00m, 1],
            [104, "open", 5.00m, 2],
            [105, "open", 7.00m, null]);
        await Semantic.SaveAsync(Mapped("customers", customers, ("id", "account_no"), ("name", "title")));
        await Semantic.SaveAsync(Mapped("orders", orders, ("id", "sale_key"), ("status", "state"), ("amount", "net"), ("customer", "account_ref")));
        return (customers, orders);
    }

    private const string CustomersWithTheirOrders =
        """
        {
          "root": {
            "id": "customers", "kind": "members", "source": { "population": "customers" }, "fields": [{ "id": "name", "path": "name" }],
            "children": [
              { "scope": "related", "through": "orders", "node": {
                "id": "by-status", "kind": "aggregate", "source": { "population": "orders" },
                "segments": [{ "id": "status", "segment": "status" }],
                "attributes": [{ "id": "orders", "attribute": "order-count" }, { "id": "amount", "attribute": "total-amount" }],
                "calculations": [{ "id": "share", "divide": [{ "attribute": "total-amount", "scope": "current" }, { "attribute": "total-amount", "scope": "total" }] }],
                "children": [{ "scope": "parentMembers", "node": {
                  "id": "orders", "kind": "members", "source": { "population": "orders" }, "fields": [{ "id": "amount", "path": "amount" }] } }] } }
            ]
          }
        }
        """;

    [Fact]
    public async Task ACustomersOrdersAreReadFromTheCustomersRowAndOnlyWhereThatRowMayBeRead()
    {
        var shop = await SeedShopAsync();

        var customers = await PageAsync(CustomersWithTheirOrders);

        // A customer is told by its key, which the page does not show, and opens into its orders by status.
        Assert.True(customers.IsRead, customers.Failure?.Message);
        Assert.Equal(new object?[] { "Ada", "Grace", "Edsger" }, Of(customers, "name"));
        Assert.Equal([new QueryPageChild("by-status", QueryChildScope.Related, "orders")], customers.Children);
        var ada = Row(customers, "Ada", "name");
        Assert.Equal(1L, ada.Identity["id"]);

        // Ada's orders: what all rows of the branch are is her orders, and not everyone's.
        var byStatus = await OpenAsync(CustomersWithTheirOrders, "by-status", [ada], version: customers.Version);
        Assert.True(byStatus.IsRead, byStatus.Failure?.Message);
        Assert.Equal<object?[]>([["open", 2L, 30.00m, 0.6m], ["shipped", 1L, 20.00m, 0.4m]], Shown(byStatus, "status", "orders", "amount", "share"));

        // A row of the branch opens further, into the orders themselves.
        var open = await OpenAsync(CustomersWithTheirOrders, "orders", [ada, Row(byStatus, "open", "status")], version: byStatus.Version);
        Assert.Equal(new object?[] { 10.00m, 20.00m }, Of(open, "amount"));
        Assert.Equal(new object?[] { 101L, 102L }, open.Rows.Select(row => row.Identity["id"]));

        // A customer with no order has a page with no rows. An order that leads to no customer is under none.
        var edsger = await OpenAsync(CustomersWithTheirOrders, "by-status", [Row(customers, "Edsger", "name")]);
        Assert.True(edsger.IsRead, edsger.Failure?.Message);
        Assert.Empty(edsger.Rows);

        // The application lets this caller read one customer. The orders of another are asked for by its key, which is
        // known: they are not read, and the answer is the one a customer that was never there gets.
        var onlyAda = new QueryContext
        {
            Restrictions = [Condition("mine", "customer", CallFixture.Apply("equals", CallFixture.Field("name"), CallFixture.Value(ValueKind.Text, "Ada")))],
        };
        var grace = Row("customers", "id", 2L);
        Assert.Equal<object?[]>([["open", 1L, 5.00m, 1m]], Shown(await OpenAsync(CustomersWithTheirOrders, "by-status", [grace]), "status", "orders", "amount", "share"));
        var refused = await OpenAsync(CustomersWithTheirOrders, "by-status", [grace], onlyAda);
        Assert.Equal(QueryPageFailureCode.PathNotFound, refused.Failure?.Code);
        Assert.Empty(refused.Rows);
        Assert.Equal(
            refused.Failure!.Message, (await OpenAsync(CustomersWithTheirOrders, "by-status", [Row("customers", "id", 999L)], onlyAda)).Failure?.Message);

        // Further down the same holds: the customer the branch starts from is asked about again, and not only the row directly above.
        var deeper = await OpenAsync(CustomersWithTheirOrders, "orders", [grace, Row("by-status", "status", "open")], onlyAda);
        Assert.Equal(QueryPageFailureCode.PathNotFound, deeper.Failure?.Code);
        Assert.Equal(new object?[] { 30.00m }, Of(await OpenAsync(CustomersWithTheirOrders, "by-status", [ada], onlyAda), "amount").Take(1));

        (string, string)[] named = [(shop.Orders.Name, "sale"), (shop.Customers.Name, "account")];
        AssertStatement("orders-of-customer", await StatementAsync(named, CustomersWithTheirOrders, null, "by-status", ada));

        // The other way: an order leads to one customer, which is read from the order's row.
        const string ordersWithTheirBuyer =
            """
            {
              "root": {
                "id": "orders", "kind": "members", "source": { "population": "orders" }, "fields": [{ "id": "amount", "path": "amount" }],
                "children": [{ "scope": "related", "through": "customer", "node": {
                  "id": "buyer", "kind": "members", "source": { "population": "customers" }, "fields": [{ "id": "name", "path": "name" }] } }]
              }
            }
            """;
        Assert.Equal(new object?[] { "Grace" }, Of(await OpenAsync(ordersWithTheirBuyer, "buyer", [Row("orders", "id", 104L)]), "name"));
        var nobody = await OpenAsync(ordersWithTheirBuyer, "buyer", [Row("orders", "id", 105L)]);
        Assert.True(nobody.IsRead, nobody.Failure?.Message);
        Assert.Empty(nobody.Rows);
        Assert.Equal(QueryPageFailureCode.PathNotFound, (await OpenAsync(ordersWithTheirBuyer, "buyer", [Row("orders", "id", 999L)])).Failure?.Code);
        AssertStatement("buyer-of-order", await StatementAsync(named, ordersWithTheirBuyer, null, "buyer", Row("orders", "id", 104L)));
    }

    // What a field that is worked out comes to

    [Fact]
    public async Task AFieldWorkedOutAsTheWayToAnotherFieldIsReadFromTheColumnThatWayEndsAt()
    {
        // Clients and their purchases, which are no populations of another test: what is defined here reads from one
        // population into the other, and stays in the layer the tests share.
        var clients = new SqlObjectName("reference", Unique("client"));
        var purchases = new SqlObjectName("reference", Unique("purchase"));
        await Engine.RunSqlAsync(Controller, $"CREATE TABLE reference.{clients.Name} (client_no int NOT NULL PRIMARY KEY, title varchar(40))");
        await Engine.RunSqlAsync(
            Controller, $"CREATE TABLE reference.{purchases.Name} (purchase_key int NOT NULL PRIMARY KEY, net decimal(12, 2), client_ref int)");
        await Engine.RunSqlAsync(Controller, $"GRANT SELECT ON reference.{clients.Name} TO abcdw_consumer");
        await Engine.RunSqlAsync(Controller, $"GRANT SELECT ON reference.{purchases.Name} TO abcdw_consumer");
        await InsertAsync(clients, ["client_no", "title"], [1, "Ada"], [2, "Grace"]);
        await InsertAsync(
            purchases, ["purchase_key", "net", "client_ref"], [101, 10.00m, 1], [102, 20.00m, 1], [103, 20.00m, 1], [104, 5.00m, 2], [105, 7.00m, null]);

        // A client's label is its name, and stands for the client. A purchase has the label of its client as a field
        // of its own, what it is worth is its amount, and its number is its key as a number: each is worked out as
        // the way to another field.
        await Semantic.SaveAsync(new Population
        {
            SingularId = "client",
            PluralId = "clients",
            EntityAttributeFields =
            [
                new() { Id = "id", Kind = ValueKind.Integer }, new() { Id = "name", Kind = ValueKind.Text },
                new() { Id = "label", Kind = ValueKind.Text, Expression = CallFixture.Field("name") },
            ],
            KeyFields = ["id"],
            RepresentationField = "label",
        });
        await Semantic.SaveAsync(new Population
        {
            SingularId = "purchase",
            PluralId = "purchases",
            EntityAttributeFields =
            [
                new() { Id = "id", Kind = ValueKind.Integer }, new() { Id = "amount", Kind = ValueKind.Number },
                new() { Id = "buyer", Kind = ValueKind.Text, Expression = CallFixture.Field("client", "label") },
                new() { Id = "worth", Kind = ValueKind.Number, Expression = CallFixture.Field("amount") },
                new() { Id = "number", Kind = ValueKind.Number, Expression = CallFixture.Field("id") },
            ],
            EntityRelationFields = [new() { Id = "client", Target = "client" }],
            KeyFields = ["id"],
        });
        await Semantic.SaveAsync(Mapped("clients", clients, ("id", "client_no"), ("name", "title")));
        await Semantic.SaveAsync(Mapped("purchases", purchases, ("id", "purchase_key"), ("amount", "net"), ("client", "client_ref")));
        static string Purchases(string rest) =>
            $$"""
            {
              "root": {
                "id": "purchases", "kind": "members", "source": { "population": "purchases" },
                "fields": [
                  { "id": "buyer", "path": "buyer" }, { "id": "worth", "path": "worth" }, { "id": "number", "path": "number" },
                  { "id": "client", "path": "client" }
                ]{{rest}}
              }
            }
            """;

        // Every purchase, by the label of its buyer and then by what it is worth. The one with no client has no buyer, and comes last.
        var page = await PageAsync(Purchases(""", "sorts": [{ "output": "buyer", "direction": "descending" }, { "output": "worth" }]"""));
        Assert.True(page.IsRead, page.Failure?.Message);
        Assert.Equal<object?[]>(
            [["Grace", 5.00m, 104m], ["Ada", 10.00m, 101m], ["Ada", 20.00m, 102m], ["Ada", 20.00m, 103m], [null, 7.00m, 105m]],
            Shown(page, "buyer", "worth", "number"));

        // Each is of the kind the field that was asked for declares, whatever its column holds.
        Assert.Equal([ValueKind.Text, ValueKind.Number, ValueKind.Number, null], page.Columns.Select(column => column.Kind));
        Assert.All(page.Rows, row => Assert.IsType<decimal>(row.Values["number"]));

        // The client of a purchase is shown as its label, which is read where its name is.
        Assert.Equal([new QueryPageRepresentation("client", "client", "label", ValueKind.Text, null)], page.Representations);
        Assert.Equal(new object?[] { "Grace", "Ada", "Ada", "Ada", null }, page.Rows.Select(row => row.Shown["client"]));
        Assert.Equal(new object?[] { 2L, 1L, 1L, 1L, null }, Of(page, "client"));

        // A condition compares it where the way leads. A purchase with no buyer is not one whose buyer is another.
        var notGrace = await PageAsync(Purchases(""", "filter": "and(not-equals(buyer, \"Grace\"), greater-than(worth, 10))" """));
        Assert.True(notGrace.IsRead, notGrace.Failure?.Message);
        Assert.Equal<object?[]>([["Ada", 20.00m], ["Ada", 20.00m]], Shown(notGrace, "buyer", "worth"));
        Assert.Equal(new object?[] { 102L, 103L }, notGrace.Rows.Select(row => row.Identity["id"]));
    }

    // Segments that are worked out: a part of a date, and a rank among the members

    /// <summary>
    /// All calls as the fixture has them, also told apart by the year and the month they were
    /// placed in, and by where each ranks among the calls that are asked: by its duration in
    /// quarters, thirds, and tenths, by the person it leads to, and by its own key.
    /// </summary>
    private static readonly Population RankedCalls = CallFixture.PlainCalls with
    {
        PluralName = "All Calls",
        PopulationSegmentFields =
        [
            .. CallFixture.Calls.PopulationSegmentFields,
            Worked("year", CallFixture.Apply("year", CallFixture.Field("placed-on"))),
            Worked("month", CallFixture.Apply("month", CallFixture.Field("placed-on"))),
            Worked("quartile", CallFixture.Apply("quartile", CallFixture.Field("duration"))),
            Worked("third", CallFixture.Apply("ntile", CallFixture.Field("duration"), CallFixture.Value(ValueKind.Integer, "3"))),
            Worked("tenth", CallFixture.Apply("decile", CallFixture.Field("duration"))),
            Worked("half-by-person", CallFixture.Apply("ntile", CallFixture.Field("person", "id"), CallFixture.Value(ValueKind.Integer, "2"))),
            Worked("half-by-key", CallFixture.Apply("ntile", CallFixture.Field("id"), CallFixture.Value(ValueKind.Integer, "2"))),
            new()
            {
                Id = "is-long",
                Kind = ValueKind.Boolean,
                Expression = CallFixture.Apply("greater-than", CallFixture.Field("duration"), CallFixture.Value(ValueKind.Integer, "50")),
            },
        ],
        PopulationAttributeFields = CallFixture.Calls.PopulationAttributeFields,
    };

    private static PopulationSegmentField Worked(string id, Expression expression) =>
        new() { Id = id, Kind = ValueKind.Integer, Expression = expression };

    /// <summary>The calls told apart by one segment, each row with its count and its average duration, opening into its calls.</summary>
    private static string CallsBy(string segment, string rest = "") =>
        $$"""
        {
          "root": {
            "id": "ranks", "kind": "aggregate", "source": { "population": "calls" },
            "segments": [{ "id": "rank", "segment": "{{segment}}" }],
            "attributes": [{ "id": "calls", "attribute": "total-calls" }, { "id": "average", "attribute": "average-duration" }],
            "children": [{ "scope": "parentMembers", "node": {
              "id": "calls", "kind": "members", "source": { "population": "calls" }, "fields": [{ "id": "id", "path": "id" }] } }]{{rest}}
          }
        }
        """;

    [Fact]
    public async Task ASegmentThatIsAPartOfADateIsWorkedOutForEachMemberAndGroupedBy()
    {
        var data = await SeedAsync();
        await Semantic.SaveAsync(RankedCalls);

        // Two calls of the last month of the year before, and one that does not say when it was placed.
        await Engine.RunSqlAsync(Controller, $"UPDATE reference.{data.Calls.Name} SET made_on = '2025-12-31' WHERE contact_key IN (1, 2)");
        await Engine.RunSqlAsync(Controller, $"UPDATE reference.{data.Calls.Name} SET made_on = NULL WHERE contact_key = 10");
        const string byMonth =
            """
            {
              "root": {
                "id": "months", "kind": "aggregate", "source": { "population": "calls" },
                "segments": [{ "id": "year", "segment": "year" }, { "id": "month", "segment": "month" }],
                "attributes": [{ "id": "calls", "attribute": "total-calls" }],
                "children": [{ "scope": "parentMembers", "node": {
                  "id": "calls", "kind": "members", "source": { "population": "calls" }, "fields": [{ "id": "id", "path": "id" }] } }]
              }
            }
            """;

        var months = await PageAsync(byMonth);

        // A year and a month are whole numbers. A call with no date has neither, and is a row of its own, which comes last.
        Assert.True(months.IsRead, months.Failure?.Message);
        Assert.Equal<object?[]>([[2025L, 12L, 2L], [2026L, 3L, 7L], [null, null, 1L]], Shown(months, "year", "month", "calls"));
        Assert.Equal([ValueKind.Integer, ValueKind.Integer, ValueKind.Integer], months.Columns.Select(column => column.Kind));

        // A row opens into the calls of its year and month, and the row of no date into the call that has none.
        Assert.Equal(new object?[] { 1L, 2L }, Of(await OpenAsync(byMonth, "calls", [RowAt(months, 0)]), "id"));
        Assert.Equal(new object?[] { 3L, 4L, 5L, 6L, 7L, 8L, 9L }, Of(await OpenAsync(byMonth, "calls", [RowAt(months, 1)]), "id"));
        Assert.Equal(new object?[] { 10L }, Of(await OpenAsync(byMonth, "calls", [RowAt(months, 2)]), "id"));

        // A filter asks a part of a date the same way.
        var ofLastYear = await PageAsync(
            """
            {
              "root": {
                "id": "calls", "kind": "members", "source": { "population": "calls" }, "fields": [{ "id": "id", "path": "id" }],
                "filter": "and(equals(year(placed-on), 2025), equals(month(placed-on), 12))"
              }
            }
            """);
        Assert.True(ofLastYear.IsRead, ofLastYear.Failure?.Message);
        Assert.Equal(new object?[] { 1L, 2L }, Of(ofLastYear, "id"));
    }

    [Fact]
    public async Task ARankPutsTheMembersInGroupsOfEqualSizeByAValueEachHas()
    {
        var data = await SeedAsync();
        await Semantic.SaveAsync(RankedCalls);

        // Ten calls with durations of 10 to 100. Quarters of them are of three, three, two, and two, the shortest calls first.
        var quarters = await PageAsync(CallsBy("quartile"));

        Assert.True(quarters.IsRead, quarters.Failure?.Message);
        Assert.Equal<object?[]>([[1L, 3L, 20m], [2L, 3L, 50m], [3L, 2L, 75m], [4L, 2L, 95m]], Shown(quarters, "rank", "calls", "average"));
        Assert.Equal(ValueKind.Integer, quarters.Columns[0].Kind);
        Assert.Equal(new object?[] { 4L, 5L, 6L }, Of(await OpenAsync(CallsBy("quartile"), "calls", [RowAt(quarters, 1)]), "id"));

        // Thirds are of four, three, and three, and every call is a tenth of its own.
        Assert.Equal<object?[]>([[1L, 4L], [2L, 3L], [3L, 3L]], Shown(await PageAsync(CallsBy("third")), "rank", "calls"));
        Assert.Equal(
            Enumerable.Range(1, 10).Select(tenth => new object?[] { (long)tenth, 1L, 10m * tenth }),
            Shown(await PageAsync(CallsBy("tenth")), "rank", "calls", "average"));

        // The rows are ordered by the rank as by anything a row shows.
        var longestFirst = await PageAsync(CallsBy("quartile", rest: """, "sorts": [{ "output": "rank", "direction": "descending" }]"""));
        Assert.Equal(new object?[] { 4L, 3L, 2L, 1L }, Of(longestFirst, "rank"));

        // By something of what a call leads to: the person, whom several calls share. Calls with the same value are
        // put in the order of their key, so the first five are one half. And by a value that is never missing.
        var byPerson = await PageAsync(CallsBy("half-by-person"));
        Assert.True(byPerson.IsRead, byPerson.Failure?.Message);
        Assert.Equal<object?[]>([[1L, 5L], [2L, 5L]], Shown(byPerson, "rank", "calls"));
        Assert.Equal(new object?[] { 1L, 2L, 3L, 4L, 5L }, Of(await OpenAsync(CallsBy("half-by-person"), "calls", [RowAt(byPerson, 0)]), "id"));
        Assert.Equal<object?[]>([[1L, 5L], [2L, 5L]], Shown(await PageAsync(CallsBy("half-by-key")), "rank", "calls"));

        // A call with no duration has no rank and takes no place among the others: the quarters are as they were,
        // and the call is a row of its own, which comes last and opens into it.
        await InsertAsync(
            data.Calls, ["contact_key", "outcome", "seconds", "made_on", "callee_ref"], [11L, "cold", null, new DateOnly(2026, 3, 11), 1]);
        var withOneUnranked = await PageAsync(CallsBy("quartile"));
        Assert.Equal<object?[]>(
            [[1L, 3L, 20m], [2L, 3L, 50m], [3L, 2L, 75m], [4L, 2L, 95m], [null, 1L, null]], Shown(withOneUnranked, "rank", "calls", "average"));
        Assert.Equal(new object?[] { 11L }, Of(await OpenAsync(CallsBy("quartile"), "calls", [RowAt(withOneUnranked, 4)]), "id"));

        // A segment that is a condition of its own tells the calls apart by whether it holds: the calls it does not
        // hold for, those it holds for, and the call it cannot be told for, which comes last. Each row opens into its calls.
        var byLength = await PageAsync(CallsBy("is-long"));
        Assert.True(byLength.IsRead, byLength.Failure?.Message);
        Assert.Equal<object?[]>([[false, 5L, 30m], [true, 5L, 80m], [null, 1L, null]], Shown(byLength, "rank", "calls", "average"));
        Assert.Equal(ValueKind.Boolean, byLength.Columns[0].Kind);
        Assert.Equal(new object?[] { 6L, 7L, 8L, 9L, 10L }, Of(await OpenAsync(CallsBy("is-long"), "calls", [RowAt(byLength, 1)]), "id"));
        Assert.Equal(new object?[] { 11L }, Of(await OpenAsync(CallsBy("is-long"), "calls", [RowAt(byLength, 2)]), "id"));

        // Calls of one and the same duration are ranked in the order of their key, the same each time.
        await Engine.RunSqlAsync(Controller, $"UPDATE reference.{data.Calls.Name} SET seconds = 5 WHERE seconds IS NOT NULL");
        var alike = await PageAsync(CallsBy("quartile"));
        Assert.Equal<object?[]>([[1L, 3L], [2L, 3L], [3L, 2L], [4L, 2L], [null, 1L]], Shown(alike, "rank", "calls"));
        Assert.Equal(new object?[] { 1L, 2L, 3L }, Of(await OpenAsync(CallsBy("quartile"), "calls", [RowAt(alike, 0)]), "id"));
        Assert.Equal(new object?[] { 9L, 10L }, Of(await OpenAsync(CallsBy("quartile"), "calls", [RowAt(alike, 3)]), "id"));
    }

    [Fact]
    public async Task ARankIsAmongTheMembersThatAreAskedWhateverNarrowsThem()
    {
        await SeedAsync();
        await Semantic.SaveAsync(RankedCalls);

        // The hot leads are calls 1, 4, 5, and 6, by the filter of the node: each is a quarter of the hot leads.
        var ofHotLeads = await PageAsync(CallsBy("quartile", rest: """, "filter": "equals(status, \"hot\")" """));
        Assert.True(ofHotLeads.IsRead, ofHotLeads.Failure?.Message);
        Assert.Equal<object?[]>([[1L, 1L, 10m], [2L, 1L, 40m], [3L, 1L, 50m], [4L, 1L, 60m]], Shown(ofHotLeads, "rank", "calls", "average"));

        // A filter of the node narrows the calls before they are ranked: the eight longer than 20, two to a quarter.
        var longer = await PageAsync(CallsBy("quartile", rest: """, "filter": "greater-than(duration, 20)" """));
        Assert.True(longer.IsRead, longer.Failure?.Message);
        Assert.Equal<object?[]>([[1L, 2L, 35m], [2L, 2L, 55m], [3L, 2L, 75m], [4L, 2L, 95m]], Shown(longer, "rank", "calls", "average"));

        // So does what the person asking has filtered, and what the application requires: the five calls to the
        // States are quarters of two, one, one, and one.
        var toTheStates = Condition("region", "call", CountryIs("US"));
        Assert.Equal<object?[]>(
            [[1L, 2L], [2L, 1L], [3L, 1L], [4L, 1L]],
            Shown(await PageAsync(CallsBy("quartile"), new() { Filters = [toTheStates] }), "rank", "calls"));
        var required = await PageAsync(CallsBy("quartile"), new() { Restrictions = [toTheStates] });
        Assert.Equal<object?[]>([[1L, 2L], [2L, 1L], [3L, 1L], [4L, 1L]], Shown(required, "rank", "calls"));
        Assert.Equal(
            new object?[] { 1L, 2L },
            Of(await OpenAsync(CallsBy("quartile"), "calls", [RowAt(required, 0)], new() { Restrictions = [toTheStates] }), "id"));
    }

    [Fact]
    public async Task TheOrdersARowLeadsToAreRankedAmongThemselves()
    {
        await SeedShopAsync();

        // All orders are also told apart by the half their amount falls in.
        await Semantic.SaveAsync(new Population
        {
            SingularId = "order",
            PluralId = "orders",
            EntityAttributeFields =
            [
                new() { Id = "id", Kind = ValueKind.Integer }, new() { Id = "status", Kind = ValueKind.Text }, new() { Id = "amount", Kind = ValueKind.Number },
            ],
            EntityRelationFields = [new() { Id = "customer", Target = "customer" }],
            KeyFields = ["id"],
            PopulationSegmentFields =
            [
                new() { Id = "status", Kind = ValueKind.Text, Expression = CallFixture.Field("status") },
                Worked("half", CallFixture.Apply("ntile", CallFixture.Field("amount"), CallFixture.Value(ValueKind.Integer, "2"))),
            ],
            PopulationAttributeFields = [new() { Id = "order-count", Kind = ValueKind.Integer, Expression = CallFixture.Members("count") }],
        });
        const string halves =
            """
            {
              "root": {
                "id": "customers", "kind": "members", "source": { "population": "customers" }, "fields": [{ "id": "name", "path": "name" }],
                "children": [
                  { "scope": "related", "through": "orders", "node": {
                    "id": "halves", "kind": "aggregate", "source": { "population": "orders" },
                    "segments": [{ "id": "half", "segment": "half" }],
                    "attributes": [{ "id": "orders", "attribute": "order-count" }],
                    "children": [{ "scope": "parentMembers", "node": {
                      "id": "orders", "kind": "members", "source": { "population": "orders" }, "fields": [{ "id": "amount", "path": "amount" }] } }] } }
                ]
              }
            }
            """;
        var customers = await PageAsync(halves);
        var ada = Row(customers, "Ada", "name");

        // Ada has orders of 10, 20, and 20. The members at hand are her orders, so they are halves of two and one:
        // among everyone's five orders, only the first of hers would be of the first half.
        var ofAda = await OpenAsync(halves, "halves", [ada]);
        Assert.True(ofAda.IsRead, ofAda.Failure?.Message);
        Assert.Equal<object?[]>([[1L, 2L], [2L, 1L]], Shown(ofAda, "half", "orders"));

        // The second half is the later of her two orders of 20, and Grace's one order is the first half of hers.
        var second = await OpenAsync(halves, "orders", [ada, RowAt(ofAda, 1)]);
        Assert.True(second.IsRead, second.Failure?.Message);
        Assert.Equal(new object?[] { 103L }, second.Rows.Select(row => row.Identity["id"]));
        Assert.Equal<object?[]>([[1L, 1L]], Shown(await OpenAsync(halves, "halves", [Row(customers, "Grace", "name")]), "half", "orders"));
    }

    /// <summary>
    /// The quarters of all calls by duration, each opening into its calls, into the hot leads
    /// among them, and into thirds of the calls of the row, which open into their calls in turn.
    /// </summary>
    private const string QuartersOpened =
        """
        {
          "root": {
            "id": "quarters", "kind": "aggregate", "source": { "population": "calls" },
            "segments": [{ "id": "quarter", "segment": "quartile" }],
            "attributes": [{ "id": "calls", "attribute": "total-calls" }],
            "children": [
              { "scope": "parentMembers", "node": {
                "id": "calls", "kind": "members", "source": { "population": "calls" }, "fields": [{ "id": "id", "path": "id" }] } },
              { "scope": "parentMembers", "node": {
                "id": "hot", "kind": "members", "source": { "population": "calls" }, "filter": "equals(status, \"hot\")",
                "fields": [{ "id": "id", "path": "id" }] } },
              { "scope": "parentMembers", "node": {
                "id": "thirds", "kind": "aggregate", "source": { "population": "calls" },
                "segments": [{ "id": "third", "segment": "third" }],
                "attributes": [{ "id": "calls", "attribute": "total-calls" }],
                "calculations": [
                  { "id": "of-quarter", "measure": { "attribute": "total-calls", "scope": "parent" } },
                  { "id": "of-all", "measure": { "attribute": "total-calls", "scope": "total" } }
                ],
                "children": [{ "scope": "parentMembers", "node": {
                  "id": "calls-of-third", "kind": "members", "source": { "population": "calls" }, "fields": [{ "id": "id", "path": "id" }] } }] } }
            ]
          }
        }
        """;

    [Fact]
    public async Task ARowThatARankTellsApartOpensIntoItsMembersAndIntoRanksAmongThem()
    {
        var data = await SeedAsync();
        await Semantic.SaveAsync(RankedCalls);
        var quarters = await PageAsync(QuartersOpened);
        Assert.Equal<object?[]>([[1L, 3L], [2L, 3L], [3L, 2L], [4L, 2L]], Shown(quarters, "quarter", "calls"));
        var second = RowAt(quarters, 1);

        // The second quarter of all calls is calls 4, 5, and 6.
        Assert.Equal(new object?[] { 4L, 5L, 6L }, Of(await OpenAsync(QuartersOpened, "calls", [second]), "id"));

        // The rank is the one the row above gave, among all calls, whatever the node below asks: all three are hot
        // leads, where among the hot leads alone only call 4 would be of the second quarter. The first quarter holds one.
        var hot = await OpenAsync(QuartersOpened, "hot", [second]);
        Assert.True(hot.IsRead, hot.Failure?.Message);
        Assert.Equal(new object?[] { 4L, 5L, 6L }, Of(hot, "id"));
        Assert.Equal(new object?[] { 1L }, Of(await OpenAsync(QuartersOpened, "hot", [RowAt(quarters, 0)]), "id"));

        // A node below ranks among the members of its row: the three calls of the quarter are a third each. What it
        // sets them against is counted where it is said to be: the row above has three calls, and there are ten in all.
        var thirds = await OpenAsync(QuartersOpened, "thirds", [second]);
        Assert.True(thirds.IsRead, thirds.Failure?.Message);
        Assert.Equal<object?[]>([[1L, 1L, 3L, 10L], [2L, 1L, 3L, 10L], [3L, 1L, 3L, 10L]], Shown(thirds, "third", "calls", "of-quarter", "of-all"));

        // And its rows open in turn: the last third of the second quarter is call 6.
        var ofLastThird = await OpenAsync(QuartersOpened, "calls-of-third", [second, RowAt(thirds, 2)]);
        Assert.True(ofLastThird.IsRead, ofLastThird.Failure?.Message);
        Assert.Equal(new object?[] { 6L }, Of(ofLastThird, "id"));

        // A row that is none of the node's is not opened: there is no ninth quarter, and no fifth third of the second.
        Assert.Equal(
            QueryPageFailureCode.PathNotFound, (await OpenAsync(QuartersOpened, "calls", [Row("quarters", "quartile", 9L)])).Failure?.Code);
        Assert.Equal(
            QueryPageFailureCode.PathNotFound,
            (await OpenAsync(QuartersOpened, "calls-of-third", [second, Row("thirds", "third", 5L)])).Failure?.Code);

        // What the engine is asked: the calls are ranked first, and grouped, or narrowed to a row, from there.
        AssertStatement("calls-by-quarter", await StatementAsync(data, QuartersOpened));
        AssertStatement("hot-leads-under-quarter", await StatementAsync(data, QuartersOpened, null, "hot", second));
        AssertStatement("thirds-under-quarter", await StatementAsync(data, QuartersOpened, null, "thirds", second));
    }

    // What is asked of the database

    /// <summary>The statement of a page of the calls, with the names a test gave the calls and the people put back to plain ones.</summary>
    private Task<string> StatementAsync(Data data, string json, QueryContext? context = null, string? node = null, params QueryRowKey[] ancestors) =>
        StatementAsync([(data.Calls.Name, "contact"), (data.People.Schema, "source_crm")], json, context, node, ancestors);

    [Fact]
    public async Task TheStatementOfAPageIsTheOneKeptForTheEngineAndHoldsNoValue()
    {
        var data = await SeedAsync();
        var restricted = new QueryContext { Restrictions = [Condition("region", "call", CountryIs("US"))] };

        var hotLeads = await StatementAsync(data, Fixture("hot-leads.query.json"), restricted);

        // The value the filter of the node states, and the one the application requires, are named and not written.
        Assert.DoesNotContain("'hot'", hotLeads);
        Assert.DoesNotContain("'US'", hotLeads);
        AssertStatement("hot-leads", hotLeads);

        // The countries: what a row is grouped by, each measure once, and the rate worked out from two of them.
        AssertStatement("countries", await StatementAsync(data, Fixture("calls-by-country.query.json"), restricted));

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
        Assert.StartsWith("The dataset population 'people' is mapped to has more than one row for the same key", repeated.Failure.Message);

        // Where the data is kept is told apart from the message, for those who may know it.
        Assert.DoesNotContain("party", repeated.Failure.Message);
        Assert.Equal($"{data.People.Schema}.{data.People.Name} (party_key)", repeated.Failure.Physical);

        // A query that does not read the people is not kept from being read by them.
        var callsAlone = await PageAsync(
            """{ "root": { "id": "calls", "kind": "members", "source": { "population": "calls" }, "fields": [{ "id": "call-id", "path": "id" }] } }""");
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
            """{ "root": { "id": "calls", "kind": "members", "source": { "population": "calls" }, "fields": [{ "id": "x", "path": "no-such-field" }] } }""");
        Assert.Equal(QueryPageFailureCode.InvalidQuery, unknown.Failure?.Code);
        Assert.NotEmpty(unknown.Failure!.Errors);

        var countries = Fixture("calls-by-country.query.json");

        // A measure over the row above has no row above it at the root: that is said of the query, before anything is read.
        var noParent = await PageAsync(
            """
            {
              "root": {
                "id": "states", "kind": "aggregate", "source": { "population": "calls" },
                "segments": [{ "id": "label", "segment": "state" }],
                "calculations": [{ "id": "of-parent", "measure": { "attribute": "total-calls", "scope": "parent" } }]
              }
            }
            """);
        Assert.Equal(QueryPageFailureCode.InvalidQuery, noParent.Failure?.Code);
        // Rows above that are not the rows the node is under: one too few, and a value of another kind.
        var short_ = await PageAsync(countries, node: "calls", ancestors: new QueryRowKey("countries", new Dictionary<string, object?> { ["country"] = "US" }));
        Assert.Equal(QueryPageFailureCode.InvalidPath, short_.Failure?.Code);
        var mistyped = await PageAsync(
            countries, node: "states", ancestors: new QueryRowKey("countries", new Dictionary<string, object?> { ["country"] = 7L }));
        Assert.Equal(QueryPageFailureCode.InvalidPath, mistyped.Failure?.Code);

        // A population mapped to a table that is none of what a query reads: the table the people are kept in, not their dataset.
        await Semantic.SaveAsync(Mapped("people", data.PeopleTable, ("id", "party_key"), ("name", "full_name"), ("country", "nation"), ("state", "region")));
        var unbound = await PageAsync(hotLeads);
        Assert.Equal(QueryPageFailureCode.NotBound, unbound.Failure?.Code);
        var told = Assert.Single(unbound.Failure!.Diagnostics);
        Assert.Equal((BindingDiagnosticCode.DatasetNotEligible, "population 'people'"), (told.Code, told.Reference));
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
