using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Npgsql;
using Xunit;

namespace AbcDw.Server.Tests;

/// <summary>
/// A query of the semantic layer asked through the API: a page of its answer, how many rows
/// there are in all when that is asked for, and what is said when it cannot be read. Each test
/// runs an API over a database of its own, with the people, the calls, and their rows.
/// </summary>
public sealed class SemanticQueryApiTests(ApiFixture api) : ApiTests(api)
{
    private const string Path = "/api/semantic/queries/pages";

    private async Task<TestApi> StartAsync()
    {
        var connection = await Api.CreateDatabaseAsync();
        var own = await Api.StartApiAsync(connection);
        await ReadAsync(await own.Client.PostAsync("/api/administration/database/setup", null), HttpStatusCode.OK);
        await CallReport.DefineAsync(own);
        await CallReport.SeedAsync(Api, own, new NpgsqlConnectionStringBuilder(connection).Database!);
        return own;
    }

    /// <summary>All calls, each with its number and who was called, the latest number first, narrowed when a condition is given.</summary>
    private static JsonObject Calls(string? filter = null)
    {
        var root = new JsonObject
        {
            ["id"] = "calls",
            ["kind"] = "members",
            ["source"] = new JsonObject { ["universalOf"] = "call" },
            ["fields"] = new JsonArray(
                new JsonObject { ["id"] = "id", ["path"] = "id" }, new JsonObject { ["id"] = "who", ["path"] = "person.name" }),
            ["sorts"] = new JsonArray(new JsonObject { ["output"] = "id", ["direction"] = "descending" }),
        };
        if (filter is not null)
        {
            root["filter"] = filter;
        }

        return new JsonObject { ["root"] = root };
    }

    private static string?[] Of(JsonNode page, string output) =>
        page["rows"]!.AsArray().Select(row => row!["values"]![output]?.ToString()).ToArray();

    [Fact]
    public async Task APageOfAQueryIsReadWithHowManyRowsThereAreInAllWhenThatIsAsked()
    {
        await using var own = await StartAsync();

        // The root is read when no node is named. The ten calls of the fixture, three to a page.
        var first = await ReadAsync(await own.Client.PostAsJsonAsync(Path, new { query = Calls(), limit = 3, total = true }), HttpStatusCode.OK);
        Assert.Equal("calls", first["node"]!.GetValue<string>());
        Assert.Equal(["10", "9", "8"], Of(first, "id"));
        Assert.Equal(10, first["total"]!.GetValue<long>());
        Assert.True(first["hasMore"]!.GetValue<bool>());

        var last = await ReadAsync(
            await own.Client.PostAsJsonAsync(Path, new { query = Calls(), node = "calls", limit = 3, offset = 9, total = true }),
            HttpStatusCode.OK);
        Assert.Equal(["1"], Of(last, "id"));
        Assert.Equal(10, last["total"]!.GetValue<long>());
        Assert.False(last["hasMore"]!.GetValue<bool>());

        // What is not asked for is not counted, and is not said.
        var notCounted = await ReadAsync(await own.Client.PostAsJsonAsync(Path, new { query = Calls(), limit = 3 }), HttpStatusCode.OK);
        Assert.Null(notCounted["total"]);

        // Narrowed by a search that takes no notice of capitals, and counted as what is left.
        var searched = await ReadAsync(
            await own.Client.PostAsJsonAsync(Path, new { query = Calls("contains(person.name, \"OF nh\")"), total = true }), HttpStatusCode.OK);
        Assert.Equal(["5", "4"], Of(searched, "id"));
        Assert.Equal(["Person of NH", "Person of NH"], Of(searched, "who"));
        Assert.Equal(2, searched["total"]!.GetValue<long>());
        var nobody = await ReadAsync(
            await own.Client.PostAsJsonAsync(Path, new { query = Calls("is-empty(person)"), total = true }), HttpStatusCode.OK);
        Assert.Equal(0, nobody["total"]!.GetValue<long>());
        Assert.Empty(nobody["rows"]!.AsArray());
    }

    [Fact]
    public async Task ASegmentIsDefinedByAPartOfADateOrARankAndAQueryTellsTheMembersApartByIt()
    {
        await using var own = await StartAsync();

        // The functions there are say what each does, the new ones among them.
        var functions = (await ReadAsync(await own.Client.GetAsync("/api/semantic/functions"), HttpStatusCode.OK)).AsArray();
        Assert.Superset(
            new HashSet<string> { "year", "month", "ntile", "decile", "quartile" },
            functions.Select(function => function!["id"]!.GetValue<string>()).ToHashSet());

        // All calls are told apart by the year they were placed in and by the quarter their duration falls in.
        var layer = await ReadAsync(await own.Client.GetAsync("/api/semantic?expressions=text"), HttpStatusCode.OK);
        var call = layer["entities"]!.AsArray().Single(entity => entity!["id"]!.GetValue<string>() == "call")!.DeepClone().AsObject();
        JsonObject Segment(string id, string expression) => new() { ["id"] = id, ["kind"] = "integer", ["expression"] = expression };
        var segments = call["universalPopulation"]!["segmentFields"]!.AsArray();
        segments.Add(Segment("placed-in", "year(placed-on)"));
        segments.Add(Segment("duration-quarter", "quartile(duration)"));
        segments.Add(Segment("duration-third", "ntile(duration, 3)"));
        await ReadAsync(await own.Client.PutAsJsonAsync("/api/semantic/entities/call", new { definition = call }), HttpStatusCode.OK);

        JsonObject By(string segment, string source = "call") => new()
        {
            ["root"] = new JsonObject
            {
                ["id"] = "groups",
                ["kind"] = "aggregate",
                ["source"] = source == "call" ? new JsonObject { ["universalOf"] = "call" } : new JsonObject { ["population"] = source },
                ["segments"] = new JsonArray(new JsonObject { ["id"] = "group", ["segment"] = segment }),
                ["attributes"] = new JsonArray(new JsonObject { ["id"] = "calls", ["attribute"] = "total-calls" }),
            },
        };

        // Ten calls with durations of 10 to 100: quarters of three, three, two, and two, thirds of four, three, and three.
        var quarters = await ReadAsync(await own.Client.PostAsJsonAsync(Path, new { query = By("duration-quarter") }), HttpStatusCode.OK);
        Assert.Equal(["1", "2", "3", "4"], Of(quarters, "group"));
        Assert.Equal(["3", "3", "2", "2"], Of(quarters, "calls"));
        Assert.Equal("integer", quarters["columns"]![0]!["kind"]!.GetValue<string>());
        var thirds = await ReadAsync(await own.Client.PostAsJsonAsync(Path, new { query = By("duration-third") }), HttpStatusCode.OK);
        Assert.Equal(["4", "3", "3"], Of(thirds, "calls"));

        // The hot leads have the segment from all calls, and are ranked among themselves: one to a quarter.
        var ofHotLeads = await ReadAsync(
            await own.Client.PostAsJsonAsync(Path, new { query = By("duration-quarter", "hot-leads") }), HttpStatusCode.OK);
        Assert.Equal(["1", "1", "1", "1"], Of(ofHotLeads, "calls"));
        var years = await ReadAsync(await own.Client.PostAsJsonAsync(Path, new { query = By("placed-in") }), HttpStatusCode.OK);
        Assert.Equal(["2026"], Of(years, "group"));
        Assert.Equal(["10"], Of(years, "calls"));

        // A rank is for a segment: it is no field of one call, no condition of a population, and no filter of a query.
        var asAField = call.DeepClone().AsObject();
        asAField["attributeFields"]!.AsArray().Add(new JsonObject { ["id"] = "tenth", ["kind"] = "integer", ["expression"] = "decile(duration)" });
        var noField = await ReadAsync(
            await own.Client.PutAsJsonAsync("/api/semantic/entities/call", new { definition = asAField }), HttpStatusCode.BadRequest);
        Assert.StartsWith(
            "The expression of field 'tenth' of entity 'call' ranks each one among the members of a population",
            noField["detail"]!.GetValue<string>());
        var noCondition = await ReadAsync(
            await own.Client.PutAsJsonAsync(
                "/api/semantic/populations/long-calls",
                new { definition = new { id = "long-calls", comprisedOf = "call", condition = "equals(decile(duration), 10)" } }),
            HttpStatusCode.BadRequest);
        Assert.StartsWith(
            "The condition of population 'long-calls' ranks each member among the others", noCondition["detail"]!.GetValue<string>());
        var noFilter = await ReadAsync(
            await own.Client.PostAsJsonAsync(Path, new { query = Calls("equals(quartile(duration), 4)") }), HttpStatusCode.BadRequest);
        Assert.Equal("InvalidQuery", noFilter["code"]!.GetValue<string>());
        Assert.Contains("ranks each member among the others", noFilter["errors"]![0]!["message"]!.GetValue<string>());

        // A filter asks a part of a date as it stands.
        var inMarch = await ReadAsync(
            await own.Client.PostAsJsonAsync(Path, new { query = Calls("and(equals(month(placed-on), 3), less-than(duration, 25))") }),
            HttpStatusCode.OK);
        Assert.Equal(["2", "1"], Of(inMarch, "id"));
    }

    [Fact]
    public async Task ARequestThatIsWrongIsRefusedAndSaysWhatIsWrong()
    {
        await using var own = await StartAsync();

        // What a request does not take, a query that is not written as one, and one that asks for what is not there.
        var unknown = await ReadAsync(await own.Client.PostAsJsonAsync(Path, new { query = Calls(), restrictions = "none" }), HttpStatusCode.BadRequest);
        Assert.StartsWith("A page is asked for with 'query'", unknown["detail"]!.GetValue<string>());
        var noQuery = await ReadAsync(await own.Client.PostAsJsonAsync(Path, new { limit = 3 }), HttpStatusCode.BadRequest);
        Assert.StartsWith("A page is asked for with 'query'", noQuery["detail"]!.GetValue<string>());

        var unread = await ReadAsync(
            await own.Client.PostAsJsonAsync(Path, new { query = new { root = new { id = "calls", kind = "everything" } } }), HttpStatusCode.BadRequest);
        Assert.Equal("The query is not written as a query is.", unread["detail"]!.GetValue<string>());
        Assert.NotEmpty(unread["errors"]!.AsArray());

        var notThere = Calls();
        notThere["root"]!["fields"]![1]!["path"] = "person.nickname";
        var invalid = await ReadAsync(await own.Client.PostAsJsonAsync(Path, new { query = notThere }), HttpStatusCode.BadRequest);
        Assert.Equal("InvalidQuery", invalid["code"]!.GetValue<string>());
        Assert.NotEmpty(invalid["errors"]!.AsArray());

        var noNode = await ReadAsync(await own.Client.PostAsJsonAsync(Path, new { query = Calls(), node = "people" }), HttpStatusCode.BadRequest);
        Assert.Equal("NodeNotFound", noNode["code"]!.GetValue<string>());
        var notANumber = await ReadAsync(await own.Client.PostAsJsonAsync(Path, new { query = Calls(), limit = "three" }), HttpStatusCode.BadRequest);
        Assert.Equal("'limit' is a whole number.", notANumber["detail"]!.GetValue<string>());

        // What stands between a query that is asked rightly and the data is how things are, and is told with what is in the way.
        var worked = Calls("greater-than(add(duration, 1), 50)");
        var notRead = await ReadAsync(await own.Client.PostAsJsonAsync(Path, new { query = worked }), HttpStatusCode.Conflict);
        Assert.Equal("NotBound", notRead["code"]!.GetValue<string>());
        Assert.Contains("works a number out with 'add'", notRead["diagnostics"]![0]!["message"]!.GetValue<string>());
    }
}
