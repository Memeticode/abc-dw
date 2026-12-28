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
