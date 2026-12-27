using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using AbcDw.Core.Tests.Semantic;
using AbcDw.Semantic;
using Npgsql;
using Xunit;

namespace AbcDw.Server.Tests;

/// <summary>
/// The reports through the API: saving one and changing it from the revision it was read at,
/// checking a definition, and reading the pages of its queries from the data. Each test runs
/// an API over a database of its own, with the model of the calls in its semantic layer.
/// </summary>
public sealed class ReportApiTests(ApiFixture api) : ApiTests(api)
{
    private const string Path = "/api/reports";
    private const string Id = "call-performance";

    private static JsonObject Report(Action<JsonObject>? change = null) => CallReport.Definition(change);

    private static JsonObject Titled(string title) => Report(report => report["title"] = title);

    /// <summary>An API over a database of its own that has been set up, with the people, the calls, and the hot leads defined.</summary>
    private async Task<(TestApi Own, string Database)> StartAsync()
    {
        var connection = await Api.CreateDatabaseAsync();
        var own = await Api.StartApiAsync(connection);
        await ReadAsync(await own.Client.PostAsync("/api/administration/database/setup", null), HttpStatusCode.OK);
        await CallReport.DefineAsync(own);
        return (own, new NpgsqlConnectionStringBuilder(connection).Database!);
    }

    private Task SeedAsync(TestApi own, string database) => CallReport.SeedAsync(Api, own, database);

    private static Task<HttpResponseMessage> PutAsync(HttpClient client, JsonObject definition, int? basedOn = null, string? comment = null, string? id = null) =>
        client.PutAsJsonAsync($"{Path}/{id ?? definition["id"]!.GetValue<string>()}", new { definition, basedOn, comment });

    private static Task<HttpResponseMessage> PageAsync(HttpClient client, object request) => client.PostAsJsonAsync($"{Path}/pages", request);

    private static (string Code, string Path)[] Errors(JsonNode answer) =>
        answer["errors"]!.AsArray().Select(error => (error!["code"]!.GetValue<string>(), error["path"]!.GetValue<string>())).ToArray();

    private static string?[] Of(JsonNode page, string output) =>
        page["rows"]!.AsArray().Select(row => row!["values"]![output]?.ToString()).ToArray();

    [Fact]
    public async Task ADatabaseThatWasNotSetUpSaysSo()
    {
        await using var own = await Api.StartApiAsync(await Api.CreateDatabaseAsync());
        var answer = await ReadAsync(await own.Client.GetAsync(Path), HttpStatusCode.Conflict);
        Assert.Equal("database-not-set-up", answer["code"]!.GetValue<string>());
        await ReadAsync(await PutAsync(own.Client, Report()), HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task AReportIsSavedReadChangedAndRemovedEachTimeFromTheRevisionItWasReadAt()
    {
        var (own, _) = await StartAsync();
        await using var disposal = own;
        var client = own.Client;

        Assert.Empty((await ReadAsync(await client.GetAsync(Path), HttpStatusCode.OK)).AsArray());
        await AssertProblemAsync(await client.GetAsync($"{Path}/{Id}"), HttpStatusCode.NotFound, "no report 'call-performance'");
        await AssertProblemAsync(await client.GetAsync($"{Path}/{Id}/history"), HttpStatusCode.NotFound);

        // A new report says no revision, and is revision 1.
        var registered = await ReadAsync(await PutAsync(client, Report(), comment: "First cut of the call report."), HttpStatusCode.OK);
        Assert.Equal((Id, 1, true), (registered["id"]!.GetValue<string>(), registered["revision"]!.GetValue<int>(), registered["changed"]!.GetValue<bool>()));

        var kept = await ReadAsync(await client.GetAsync($"{Path}/{Id}"), HttpStatusCode.OK);
        Assert.Equal((1, true), (kept["revision"]!.GetValue<int>(), kept["holds"]!.GetValue<bool>()));
        Assert.True(JsonNode.DeepEquals(Report(), kept["definition"]), "The report is read back as it was saved.");
        Assert.Empty(kept["errors"]!.AsArray());

        var listed = Assert.Single((await ReadAsync(await client.GetAsync(Path), HttpStatusCode.OK)).AsArray())!;
        Assert.Equal(
            (Id, "Call performance", 1, true),
            (listed["id"]!.GetValue<string>(), listed["title"]!.GetValue<string>(), listed["revision"]!.GetValue<int>(), listed["holds"]!.GetValue<bool>()));

        // A change says the revision it was made from, and what is kept already is no change.
        var changed = await ReadAsync(await PutAsync(client, Titled("How the calls went"), basedOn: 1, comment: "A title that says more."), HttpStatusCode.OK);
        Assert.Equal((2, true), (changed["revision"]!.GetValue<int>(), changed["changed"]!.GetValue<bool>()));
        var again = await ReadAsync(await PutAsync(client, Titled("How the calls went"), basedOn: 2), HttpStatusCode.OK);
        Assert.Equal((2, false), (again["revision"]!.GetValue<int>(), again["changed"]!.GetValue<bool>()));

        // Made from a revision that is no longer the latest, a change is refused, and told what the report is at.
        var stale = await ReadAsync(await PutAsync(client, Titled("Calls"), basedOn: 1), HttpStatusCode.Conflict);
        Assert.Equal((1, 2), (stale["basedOn"]!.GetValue<int>(), stale["latest"]!.GetValue<int>()));
        Assert.Contains("was changed since revision 1, and is at revision 2 now", stale["detail"]!.GetValue<string>(), StringComparison.Ordinal);
        var taken = await ReadAsync(await PutAsync(client, Titled("Calls")), HttpStatusCode.Conflict);
        Assert.Null(taken["basedOn"]);
        Assert.Equal(2, taken["latest"]!.GetValue<int>());
        Assert.Equal("How the calls went", (await ReadAsync(await client.GetAsync($"{Path}/{Id}"), HttpStatusCode.OK))["definition"]!["title"]!.GetValue<string>());

        var history = (await ReadAsync(await client.GetAsync($"{Path}/{Id}/history"), HttpStatusCode.OK)).AsArray();
        Assert.Equal(
            [(2, "Changed", "A title that says more."), (1, "Registered", "First cut of the call report.")],
            history.Select(entry => (entry!["revision"]!.GetValue<int>(), entry["change"]!.GetValue<string>(), entry["comment"]!.GetValue<string>())));
        Assert.All(history, entry => Assert.NotNull(entry!["changedBy"]));
        Assert.True(JsonNode.DeepEquals(Report(), history[1]!["definition"]));

        // A removal says the revision it removes, by the same rule. The history stays.
        await AssertProblemAsync(await client.DeleteAsync($"{Path}/{Id}"), HttpStatusCode.BadRequest, "says the revision");
        var early = await ReadAsync(await client.DeleteAsync($"{Path}/{Id}?basedOn=1"), HttpStatusCode.Conflict);
        Assert.Equal(2, early["latest"]!.GetValue<int>());
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"{Path}/{Id}?basedOn=2&comment=No%20one%20reads%20it.")).StatusCode);
        await AssertProblemAsync(await client.GetAsync($"{Path}/{Id}"), HttpStatusCode.NotFound);
        Assert.Empty((await ReadAsync(await client.GetAsync(Path), HttpStatusCode.OK)).AsArray());
        var after = (await ReadAsync(await client.GetAsync($"{Path}/{Id}/history"), HttpStatusCode.OK)).AsArray();
        Assert.Equal((3, "Removed", "No one reads it."), (
            after[0]!["revision"]!.GetValue<int>(), after[0]!["change"]!.GetValue<string>(), after[0]!["comment"]!.GetValue<string>()));
        Assert.Null(after[0]!["definition"]);
        await AssertProblemAsync(await client.DeleteAsync($"{Path}/{Id}?basedOn=2"), HttpStatusCode.Conflict, "was removed, at revision 3");
        await AssertProblemAsync(await client.DeleteAsync($"{Path}/never-there?basedOn=1"), HttpStatusCode.NotFound);

        // Registered again, it goes on from its history.
        Assert.Equal(4, (await ReadAsync(await PutAsync(client, Report()), HttpStatusCode.OK))["revision"]!.GetValue<int>());
    }

    [Fact]
    public async Task AReportThatDoesNotHoldOrIsNotWrittenAsOneIsNotSavedAndIsToldEverythingThatIsWrong()
    {
        var (own, _) = await StartAsync();
        await using var disposal = own;
        var client = own.Client;
        var wrong = Report(report =>
        {
            report["root"]!["children"]![0]!["output"] = "cals";
            report["root"]!["children"]![1]!["levels"]![2]!["columns"]![2]!["output"] = "hot-rate";
        });
        var unwritten = Report(report => report["root"]!["children"]![1]!["kind"] = "chart");

        // Read as a report, and found not to hold against the model.
        var refused = await ReadAsync(await PutAsync(client, wrong), HttpStatusCode.BadRequest);
        Assert.Equal(
            [("UnknownOutput", "$.root.children[0].output"), ("UnknownOutput", "$.root.children[1].levels[2].columns[2].output")], Errors(refused));
        Assert.Equal(("breakdown", "geography", "calls"), (
            refused["errors"]![1]!["element"]!.GetValue<string>(), refused["errors"]![1]!["query"]!.GetValue<string>(),
            refused["errors"]![1]!["node"]!.GetValue<string>()));
        Assert.Contains("2 things are wrong with it", refused["detail"]!.GetValue<string>(), StringComparison.Ordinal);

        // Not read as a report at all.
        Assert.Equal([("UnknownKind", "$.root.children[1].kind")], Errors(await ReadAsync(await PutAsync(client, unwritten), HttpStatusCode.BadRequest)));

        // The address and the definition name the same report, a definition is carried, and a revision is a number.
        await AssertProblemAsync(await PutAsync(client, Report(), id: "other-report"), HttpStatusCode.BadRequest, "the address names 'other-report'");
        await AssertProblemAsync(await client.PutAsJsonAsync($"{Path}/{Id}", new { comment = "Nothing" }), HttpStatusCode.BadRequest, "no definition");
        await AssertProblemAsync(
            await client.PutAsJsonAsync($"{Path}/{Id}", new { definition = Report(), basedOn = "1" }), HttpStatusCode.BadRequest, "'basedOn' is the number");
        Assert.Empty((await ReadAsync(await client.GetAsync(Path), HttpStatusCode.OK)).AsArray());

        // A definition is checked without being saved, and what its queries give is told with it.
        var holds = await ReadAsync(await client.PostAsJsonAsync($"{Path}/describe", new { definition = Report() }), HttpStatusCode.OK);
        Assert.True(holds["holds"]!.GetValue<bool>());
        Assert.Empty(holds["errors"]!.AsArray());
        Assert.Equal(
            [("overview", "summary", "one"), ("geography", "countries", "eachCombination")],
            holds["queries"]!.AsArray().Select(query => (
                query!["id"]!.GetValue<string>(), query["description"]!["root"]!["id"]!.GetValue<string>(),
                query["description"]!["root"]!["rows"]!.GetValue<string>())));

        // What is wrong with the text and what is wrong with the report are answered alike, as what to put right.
        var checkedWrong = await ReadAsync(await client.PostAsJsonAsync($"{Path}/describe", new { definition = wrong }), HttpStatusCode.OK);
        Assert.False(checkedWrong["holds"]!.GetValue<bool>());
        Assert.Equal(Errors(refused), Errors(checkedWrong));
        Assert.Equal(2, checkedWrong["queries"]!.AsArray().Count);
        var checkedUnwritten = await ReadAsync(await client.PostAsJsonAsync($"{Path}/describe", new { definition = unwritten }), HttpStatusCode.OK);
        Assert.Equal((false, 0), (checkedUnwritten["holds"]!.GetValue<bool>(), checkedUnwritten["queries"]!.AsArray().Count));
        Assert.Equal([("UnknownKind", "$.root.children[1].kind")], Errors(checkedUnwritten));
        await AssertProblemAsync(
            await client.PostAsJsonAsync($"{Path}/describe", new { definition = Report(), save = true }), HttpStatusCode.BadRequest, "nothing else");
        Assert.Empty((await ReadAsync(await client.GetAsync(Path), HttpStatusCode.OK)).AsArray());
    }

    [Fact]
    public async Task AChangeToTheSemanticLayerLeavesAReportReadAndToldThatItNoLongerHolds()
    {
        var (own, _) = await StartAsync();
        await using var disposal = own;
        var client = own.Client;
        await ReadAsync(await PutAsync(client, Report()), HttpStatusCode.OK);

        await new SemanticController(own.Sql).SaveAsync(CallFixture.Call(new UniversalPopulation
        {
            Name = CallFixture.OfAllCalls.Name,
            SegmentFields = CallFixture.OfAllCalls.SegmentFields,
            AttributeFields = [new() { Id = "calls-made", Kind = ValueKind.Integer, Expression = CallFixture.Apply("count") }],
        }));

        var listed = Assert.Single((await ReadAsync(await client.GetAsync(Path), HttpStatusCode.OK)).AsArray())!;
        Assert.Equal((1, false), (listed["revision"]!.GetValue<int>(), listed["holds"]!.GetValue<bool>()));
        var kept = await ReadAsync(await client.GetAsync($"{Path}/{Id}"), HttpStatusCode.OK);
        Assert.False(kept["holds"]!.GetValue<bool>());
        Assert.True(JsonNode.DeepEquals(Report(), kept["definition"]));
        Assert.Equal(("UnknownAttribute", "$.queries[0].query.root.attributes[0].attribute"), Errors(kept)[0]);
        Assert.Equal("overview", kept["errors"]![0]!["query"]!.GetValue<string>());

        // Saved as it is, it is refused. Put right, it is the next revision.
        await ReadAsync(await PutAsync(client, Report(), basedOn: 1), HttpStatusCode.BadRequest);
        var putRight = JsonNode.Parse(Report().ToJsonString().Replace("\"total-calls\"", "\"calls-made\"", StringComparison.Ordinal))!.AsObject();
        Assert.Equal(2, (await ReadAsync(await PutAsync(client, putRight, basedOn: 1), HttpStatusCode.OK))["revision"]!.GetValue<int>());
        Assert.True((await ReadAsync(await client.GetAsync($"{Path}/{Id}"), HttpStatusCode.OK))["holds"]!.GetValue<bool>());
    }

    [Fact]
    public async Task EveryoneReadsChecksSavesAndAsksForPagesAndOnlyEngineersRemove()
    {
        var (own, _) = await StartAsync();
        await using var disposal = own;
        var consumer = await own.SignedInAsAsync(UserRole.Consumer, "carla");
        var engineer = await own.SignedInAsAsync(UserRole.Engineer, "edgar");

        // A report shows nothing its reader could not ask for, so whoever is signed in saves one, and changes one.
        var saved = await ReadAsync(await PutAsync(consumer, Report(), comment: "What I look at each morning."), HttpStatusCode.OK);
        Assert.Equal(1, saved["revision"]!.GetValue<int>());
        Assert.Equal(2, (await ReadAsync(await PutAsync(engineer, Titled("How the calls went"), basedOn: 1), HttpStatusCode.OK))["revision"]!.GetValue<int>());
        Assert.Equal(3, (await ReadAsync(await PutAsync(consumer, Titled("Calls"), basedOn: 2), HttpStatusCode.OK))["revision"]!.GetValue<int>());
        Assert.Equal(
            ["carla", "edgar", "carla"],
            (await ReadAsync(await consumer.GetAsync($"{Path}/{Id}/history"), HttpStatusCode.OK)).AsArray().Select(entry => entry!["changedBy"]!.GetValue<string>()));

        Assert.Single((await ReadAsync(await consumer.GetAsync(Path), HttpStatusCode.OK)).AsArray());
        await ReadAsync(await consumer.GetAsync($"{Path}/{Id}"), HttpStatusCode.OK);
        Assert.True((await ReadAsync(await consumer.PostAsJsonAsync($"{Path}/describe", new { definition = Report() }), HttpStatusCode.OK))["holds"]!.GetValue<bool>());

        // A page is asked for by everyone too. Here nothing is mapped, which is said, and is no refusal of the person.
        var unmapped = await ReadAsync(await PageAsync(consumer, new { report = Id, query = "overview", node = "summary" }), HttpStatusCode.Conflict);
        Assert.Equal("NotBound", unmapped["code"]!.GetValue<string>());

        // Removing one takes an engineer.
        await AssertProblemAsync(await consumer.DeleteAsync($"{Path}/{Id}?basedOn=3"), HttpStatusCode.Forbidden, "yours is Consumer");
        Assert.Equal(HttpStatusCode.NoContent, (await engineer.DeleteAsync($"{Path}/{Id}?basedOn=3")).StatusCode);
    }

    [Fact]
    public async Task ThePagesOfAReportAreReadFromTheDataEachRowOpenedWithTheIdentityItWasGiven()
    {
        var (own, database) = await StartAsync();
        await using var disposal = own;
        await SeedAsync(own, database);
        await ReadAsync(await PutAsync(own.Client, Report()), HttpStatusCode.OK);
        var consumer = await own.SignedInAsAsync(UserRole.Consumer, "carla");

        // The count of all calls: one row, told by nothing.
        var summary = await ReadAsync(await PageAsync(consumer, new { report = Id, query = "overview", node = "summary" }), HttpStatusCode.OK);
        Assert.Equal(["10"], Of(summary, "calls"));
        Assert.Empty(summary["rows"]![0]!["identity"]!.AsObject());
        Assert.Equal(("calls", "integer", false), (
            summary["columns"]![0]!["id"]!.GetValue<string>(), summary["columns"]![0]!["kind"]!.GetValue<string>(),
            summary["columns"]![0]!["nullable"]!.GetValue<bool>()));

        // The countries, each with what it opens into.
        var countries = await ReadAsync(await PageAsync(consumer, new { report = Id, query = "geography", node = "countries" }), HttpStatusCode.OK);
        Assert.Equal(["CA", "US"], Of(countries, "label"));
        Assert.Equal(["5", "5"], Of(countries, "calls"));
        Assert.Equal(["1", "3"], Of(countries, "hot"));
        Assert.Equal(["0.2", "0.6"], Of(countries, "hot-rate"));
        Assert.Equal(("states", "parentMembers"), (countries["children"]![0]!["node"]!.GetValue<string>(), countries["children"]![0]!["scope"]!.GetValue<string>()));
        Assert.False(countries["hasMore"]!.GetValue<bool>());
        var version = countries["version"]!.GetValue<string>();

        // The states under the United States, asked for with the row as the page gave it, and the page it came from.
        var us = new { node = "countries", identity = countries["rows"]![1]!["identity"]!.DeepClone() };
        var states = await ReadAsync(
            await PageAsync(consumer, new { report = Id, query = "geography", node = "states", ancestors = new[] { us }, version }), HttpStatusCode.OK);
        Assert.Equal(["MA", "NH"], Of(states, "label"));
        Assert.Equal(["3", "2"], Of(states, "calls"));
        Assert.Equal(["0.3333333333", "1"], Of(states, "hot-rate"));
        Assert.Equal(["0.6", "0.4"], Of(states, "share-of-parent"));

        // A page of one row from the second on: its share is still of the whole country, not of what the page shows.
        var second = await ReadAsync(
            await PageAsync(consumer, new { report = Id, query = "geography", node = "states", ancestors = new[] { us }, offset = 1, limit = 1 }),
            HttpStatusCode.OK);
        Assert.Equal(["NH"], Of(second, "label"));
        Assert.Equal(["0.4"], Of(second, "share-of-parent"));
        Assert.Equal((1, 1, false), (second["offset"]!.GetValue<int>(), second["limit"]!.GetValue<int>(), second["hasMore"]!.GetValue<bool>()));

        // The calls under Massachusetts, each told by its key, which comes back as the text it was written as.
        var ma = new { node = "states", identity = states["rows"]![0]!["identity"]!.DeepClone() };
        var calls = await ReadAsync(
            await PageAsync(consumer, new { report = Id, query = "geography", node = "calls", ancestors = new[] { us, ma } }), HttpStatusCode.OK);
        Assert.Equal(["1", "2", "3"], Of(calls, "call-id"));
        Assert.Equal(["Person of MA", "Person of MA", "Person of MA"], Of(calls, "person"));
        Assert.Equal(["hot", "cold", "cold"], Of(calls, "status"));
        Assert.Equal("1", calls["rows"]![0]!["identity"]!["id"]!.GetValue<string>());
        Assert.Empty(calls["children"]!.AsArray());

        // A definition that is not saved is read the same way: here one table of the states of every country.
        var unsaved = Report(report =>
        {
            report["id"] = "by-state";
            var query = report["queries"]![1]!["query"]!["root"]!["children"]![0]!["node"]!.DeepClone();
            query.AsObject().Remove("children");
            query["calculations"]!.AsArray().RemoveAt(2);
            report["queries"] = new JsonArray(new JsonObject { ["id"] = "states", ["query"] = new JsonObject { ["root"] = query } });
            report["root"] = new JsonObject
            {
                ["id"] = "states", ["kind"] = "table", ["title"] = "States", ["query"] = "states",
                ["levels"] = new JsonArray(new JsonObject
                {
                    ["node"] = "states",
                    ["columns"] = new JsonArray(new JsonObject { ["output"] = "label", ["label"] = "State" }),
                }),
            };
        });
        var byState = await ReadAsync(await PageAsync(consumer, new { definition = unsaved, query = "states", node = "states" }), HttpStatusCode.OK);
        Assert.Equal(["MA", "NH", "ON"], Of(byState, "label"));
        Assert.Single((await ReadAsync(await consumer.GetAsync(Path), HttpStatusCode.OK)).AsArray());
    }

    [Fact]
    public async Task APageThatCannotBeReadSaysWhyAndARequestSaysNothingOfWhatNarrowsIt()
    {
        var (own, database) = await StartAsync();
        await using var disposal = own;
        await SeedAsync(own, database);
        await ReadAsync(await PutAsync(own.Client, Report()), HttpStatusCode.OK);
        var consumer = await own.SignedInAsAsync(UserRole.Consumer, "carla");
        var engineer = await own.SignedInAsAsync(UserRole.Engineer, "edgar");
        async Task<JsonNode> RefusedAsync(HttpStatusCode status, string code, object request, HttpClient? client = null)
        {
            var answer = await ReadAsync(await PageAsync(client ?? consumer, request), status);
            Assert.Equal(code, answer["code"]!.GetValue<string>());
            return answer;
        }

        object Under(object? country) => new { node = "countries", identity = new { country } };
        object States(params object[] ancestors) => new { report = Id, query = "geography", node = "states", ancestors };

        // A row that is not there, whether it was made up or is gone: the same answer, and no rows.
        var forged = await RefusedAsync(HttpStatusCode.Conflict, "PathNotFound", States(Under("ZZ")));
        Assert.Contains("is not a row of that node now", forged["detail"]!.GetValue<string>(), StringComparison.Ordinal);

        // Rows that are not the rows the node is under at all: none, of another node, with another part, of another kind.
        await RefusedAsync(HttpStatusCode.BadRequest, "InvalidPath", States());
        await RefusedAsync(HttpStatusCode.BadRequest, "InvalidPath", States(new { node = "states", identity = new { state = "MA" } }));
        await RefusedAsync(HttpStatusCode.BadRequest, "InvalidPath", States(new { node = "countries", identity = new { label = "US" } }));
        await RefusedAsync(HttpStatusCode.BadRequest, "InvalidPath", States(Under(840)));
        await RefusedAsync(HttpStatusCode.BadRequest, "InvalidPath", States(Under(new[] { "US" })));
        await RefusedAsync(HttpStatusCode.BadRequest, "NodeNotFound", new { report = Id, query = "geography", node = "regions" });

        // A page asked under rows that were read before something changed.
        await RefusedAsync(
            HttpStatusCode.Conflict, "StaleRequest",
            new { report = Id, query = "geography", node = "states", ancestors = new[] { Under("US") }, version = "0000000000000000" });

        // What a request may say, and nothing else: least of all what narrows the page.
        await AssertProblemAsync(await PageAsync(consumer, new { report = "never-there", query = "overview", node = "summary" }), HttpStatusCode.NotFound);
        await AssertProblemAsync(await PageAsync(consumer, new { report = Id, query = "regions", node = "summary" }), HttpStatusCode.NotFound, "has no query 'regions'");
        foreach (var request in new object[]
                 {
                     new { report = Id, query = "overview", node = "summary", restrictions = Array.Empty<object>() },
                     new { report = Id, query = "overview", node = "summary", filters = Array.Empty<object>() },
                     new { report = Id, query = "overview", node = "summary", context = new { } },
                     new { report = Id, definition = Report(), query = "overview", node = "summary" },
                     new { query = "overview", node = "summary" },
                     new { report = Id, node = "summary" },
                 })
        {
            await AssertProblemAsync(await PageAsync(consumer, request), HttpStatusCode.BadRequest, "is not for a request to say");
        }

        await AssertProblemAsync(
            await PageAsync(consumer, new { report = Id, query = "geography", node = "countries", ancestors = "US" }), HttpStatusCode.BadRequest, "are a list");
        await AssertProblemAsync(
            await PageAsync(consumer, new { report = Id, query = "overview", node = "summary", limit = 0 }), HttpStatusCode.BadRequest);
        await AssertProblemAsync(
            await PageAsync(consumer, new { definition = Report(report => report["root"]!["kind"] = "chart"), query = "overview", node = "summary" }),
            HttpStatusCode.BadRequest, "not written as a report");

        // A column the data no longer has: said to everyone, and where it was only to those who may know where data is kept.
        await Api.ExecuteAsync("ALTER TABLE reference.call DROP COLUMN status", database);
        var asConsumer = await RefusedAsync(HttpStatusCode.Conflict, "NotBound", new { report = Id, query = "geography", node = "countries" });
        var asEngineer = await RefusedAsync(HttpStatusCode.Conflict, "NotBound", new { report = Id, query = "geography", node = "countries" }, engineer);
        Assert.Equal("ColumnMissing", asConsumer["diagnostics"]![0]!["code"]!.GetValue<string>());
        Assert.Null(asConsumer["diagnostics"]![0]!["physical"]);
        Assert.Null(asConsumer["physical"]);
        Assert.DoesNotContain("person_id", asConsumer.ToJsonString(), StringComparison.Ordinal);
        var where = asEngineer["diagnostics"]![0]!["physical"]!.GetValue<string>();
        Assert.Contains("call", where, StringComparison.Ordinal);
        Assert.Contains("status", where, StringComparison.Ordinal);
    }
}
