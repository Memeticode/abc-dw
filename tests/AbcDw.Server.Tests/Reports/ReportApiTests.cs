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

        await new SemanticController(own.Sql).SaveAsync(CallFixture.PlainCalls with
        {
            PluralName = CallFixture.Calls.PluralName,
            PopulationSegmentFields = CallFixture.Calls.PopulationSegmentFields,
            PopulationAttributeFields = [new() { Id = "calls-made", Kind = ValueKind.Integer, Expression = CallFixture.Members("count") }],
        });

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
        var unmapped = await ReadAsync(await PageAsync(consumer, new { report = Id, revision = 3, query = "overview", node = "summary" }), HttpStatusCode.Conflict);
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
        var summary = await ReadAsync(await PageAsync(consumer, new { report = Id, revision = 1, query = "overview", node = "summary" }), HttpStatusCode.OK);
        Assert.Equal(["10"], Of(summary, "calls"));
        Assert.Empty(summary["rows"]![0]!["identity"]!.AsObject());
        Assert.Equal(("calls", "integer", false), (
            summary["columns"]![0]!["id"]!.GetValue<string>(), summary["columns"]![0]!["kind"]!.GetValue<string>(),
            summary["columns"]![0]!["nullable"]!.GetValue<bool>()));

        // The countries, each with what it opens into.
        var countries = await ReadAsync(await PageAsync(consumer, new { report = Id, revision = 1, query = "geography", node = "countries" }), HttpStatusCode.OK);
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
            await PageAsync(consumer, new { report = Id, revision = 1, query = "geography", node = "states", ancestors = new[] { us }, version }), HttpStatusCode.OK);
        Assert.Equal(["MA", "NH"], Of(states, "label"));
        Assert.Equal(["3", "2"], Of(states, "calls"));
        Assert.Equal(["0.3333333333", "1"], Of(states, "hot-rate"));
        Assert.Equal(["0.6", "0.4"], Of(states, "share-of-parent"));

        // A page of one row from the second on: its share is still of the whole country, not of what the page shows.
        var second = await ReadAsync(
            await PageAsync(consumer, new { report = Id, revision = 1, query = "geography", node = "states", ancestors = new[] { us }, offset = 1, limit = 1 }),
            HttpStatusCode.OK);
        Assert.Equal(["NH"], Of(second, "label"));
        Assert.Equal(["0.4"], Of(second, "share-of-parent"));
        Assert.Equal((1, 1, false), (second["offset"]!.GetValue<int>(), second["limit"]!.GetValue<int>(), second["hasMore"]!.GetValue<bool>()));

        // The calls under Massachusetts, each told by its key, which comes back as the text it was written as.
        var ma = new { node = "states", identity = states["rows"]![0]!["identity"]!.DeepClone() };
        var calls = await ReadAsync(
            await PageAsync(consumer, new { report = Id, revision = 1, query = "geography", node = "calls", ancestors = new[] { us, ma } }), HttpStatusCode.OK);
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
        object States(params object[] ancestors) => new { report = Id, revision = 1, query = "geography", node = "states", ancestors };

        // A row that is not there, whether it was made up or is gone: the same answer, and no rows.
        var forged = await RefusedAsync(HttpStatusCode.Conflict, "PathNotFound", States(Under("ZZ")));
        Assert.Contains("is not a row of that node now", forged["detail"]!.GetValue<string>(), StringComparison.Ordinal);

        // Rows that are not the rows the node is under at all: none, of another node, with another part, of another kind.
        await RefusedAsync(HttpStatusCode.BadRequest, "InvalidPath", States());
        await RefusedAsync(HttpStatusCode.BadRequest, "InvalidPath", States(new { node = "states", identity = new { state = "MA" } }));
        await RefusedAsync(HttpStatusCode.BadRequest, "InvalidPath", States(new { node = "countries", identity = new { label = "US" } }));
        await RefusedAsync(HttpStatusCode.BadRequest, "InvalidPath", States(Under(840)));
        await RefusedAsync(HttpStatusCode.BadRequest, "InvalidPath", States(Under(new[] { "US" })));
        await RefusedAsync(HttpStatusCode.BadRequest, "NodeNotFound", new { report = Id, revision = 1, query = "geography", node = "regions" });

        // A page asked under rows that were read before something changed.
        await RefusedAsync(
            HttpStatusCode.Conflict, "StaleRequest",
            new { report = Id, revision = 1, query = "geography", node = "states", ancestors = new[] { Under("US") }, version = "0000000000000000" });

        // What a request may say, and nothing else: least of all what narrows the page.
        await AssertProblemAsync(await PageAsync(consumer, new { report = "never-there", revision = 1, query = "overview", node = "summary" }), HttpStatusCode.NotFound);
        await AssertProblemAsync(await PageAsync(consumer, new { report = Id, revision = 1, query = "regions", node = "summary" }), HttpStatusCode.NotFound, "has no query 'regions'");
        foreach (var request in new object[]
                 {
                     new { report = Id, revision = 1, query = "overview", node = "summary", restrictions = Array.Empty<object>() },
                     new { report = Id, revision = 1, query = "overview", node = "summary", filters = Array.Empty<object>() },
                     new { report = Id, revision = 1, query = "overview", node = "summary", context = new { } },
                     new { report = Id, definition = Report(), query = "overview", node = "summary" },
                     new { query = "overview", node = "summary" },
                     new { report = Id, revision = 1, node = "summary" },
                 })
        {
            await AssertProblemAsync(await PageAsync(consumer, request), HttpStatusCode.BadRequest, "is not for a request to say");
        }

        await AssertProblemAsync(
            await PageAsync(consumer, new { report = Id, revision = 1, query = "geography", node = "countries", ancestors = "US" }), HttpStatusCode.BadRequest, "are a list");
        await AssertProblemAsync(
            await PageAsync(consumer, new { report = Id, revision = 1, query = "overview", node = "summary", limit = 0 }), HttpStatusCode.BadRequest);
        await AssertProblemAsync(
            await PageAsync(consumer, new { definition = Report(report => report["root"]!["kind"] = "chart"), query = "overview", node = "summary" }),
            HttpStatusCode.BadRequest, "not written as a report");

        // A column the data no longer has: said to everyone, and where it was only to those who may know where data is kept.
        await Api.ExecuteAsync("ALTER TABLE reference.call DROP COLUMN status", database);
        var asConsumer = await RefusedAsync(HttpStatusCode.Conflict, "NotBound", new { report = Id, revision = 1, query = "geography", node = "countries" });
        var asEngineer = await RefusedAsync(HttpStatusCode.Conflict, "NotBound", new { report = Id, revision = 1, query = "geography", node = "countries" }, engineer);
        Assert.Equal("ColumnMissing", asConsumer["diagnostics"]![0]!["code"]!.GetValue<string>());
        Assert.Null(asConsumer["diagnostics"]![0]!["physical"]);
        Assert.Null(asConsumer["physical"]);
        Assert.DoesNotContain("person_id", asConsumer.ToJsonString(), StringComparison.Ordinal);
        var where = asEngineer["diagnostics"]![0]!["physical"]!.GetValue<string>();
        Assert.Contains("call", where, StringComparison.Ordinal);
        Assert.Contains("status", where, StringComparison.Ordinal);
    }

    [Fact]
    public async Task APageOfAKeptReportIsAskedOfTheRevisionItWasReadAtAndRefusedOnceTheReportWasSavedAgain()
    {
        var (own, database) = await StartAsync();
        await using var disposal = own;
        await SeedAsync(own, database);
        await ReadAsync(await PutAsync(own.Client, Report()), HttpStatusCode.OK);
        var consumer = await own.SignedInAsAsync(UserRole.Consumer, "carla");
        async Task<JsonNode> ChangedAsync(object request, int requested, int latest)
        {
            var answer = await ReadAsync(await PageAsync(consumer, request), HttpStatusCode.Conflict);
            Assert.Equal(
                ("ReportRevisionChanged", Id, requested, latest),
                (answer["code"]!.GetValue<string>(), answer["report"]!.GetValue<string>(), answer["requested"]!.GetValue<int>(),
                    answer["latest"]!.GetValue<int>()));
            return answer;
        }

        // Someone opens the report at revision 1, and reads the countries.
        var countries = await ReadAsync(await PageAsync(consumer, new { report = Id, revision = 1, query = "geography", node = "countries" }), HttpStatusCode.OK);
        Assert.Equal(["0.2", "0.6"], Of(countries, "hot-rate"));
        var us = new { node = "countries", identity = countries["rows"]![1]!["identity"]!.DeepClone() };
        var version = countries["version"]!.GetValue<string>();

        // A kept report is asked for at a revision, which is a whole number, and a definition that is not saved has none.
        await AssertProblemAsync(await PageAsync(consumer, new { report = Id, query = "geography", node = "countries" }), HttpStatusCode.BadRequest, "says the revision");
        foreach (var revision in new object?[] { "1", 1.5, null, new[] { 1 } })
        {
            await AssertProblemAsync(
                await PageAsync(consumer, new { report = Id, revision, query = "geography", node = "countries" }), HttpStatusCode.BadRequest, "says the revision");
        }

        await AssertProblemAsync(
            await PageAsync(consumer, new { definition = Report(), revision = 1, query = "overview", node = "summary" }), HttpStatusCode.BadRequest,
            "has no revision");

        // Someone else saves it again: the same query, node, and output, and another calculation under the same name.
        var again = Report(report => report["queries"]![1]!["query"]!["root"]!["calculations"]![1]!["divide"]![1]!["scope"] = "total");
        Assert.Equal(2, (await ReadAsync(await PutAsync(own.Client, again, basedOn: 1), HttpStatusCode.OK))["revision"]!.GetValue<int>());

        // What the first still shows is of revision 1. Nothing more is read under it: not its first rows, not a later page, not the rows under a row.
        var refused = await ChangedAsync(new { report = Id, revision = 1, query = "geography", node = "countries" }, 1, 2);
        Assert.Contains("is at revision 2, and the page was asked of revision 1", refused["detail"]!.GetValue<string>(), StringComparison.Ordinal);
        await ChangedAsync(new { report = Id, revision = 1, query = "geography", node = "countries", offset = 1, limit = 1 }, 1, 2);
        await ChangedAsync(new { report = Id, revision = 1, query = "geography", node = "states", ancestors = new[] { us }, version }, 1, 2);
        await ChangedAsync(new { report = Id, revision = 1, query = "overview", node = "summary" }, 1, 2);
        await ChangedAsync(new { report = Id, revision = 3, query = "overview", node = "summary" }, 3, 2);

        // Read again, it is at revision 2, and its pages are of what revision 2 asks.
        Assert.Equal(2, (await ReadAsync(await consumer.GetAsync($"{Path}/{Id}"), HttpStatusCode.OK))["revision"]!.GetValue<int>());
        var now = await ReadAsync(await PageAsync(consumer, new { report = Id, revision = 2, query = "geography", node = "countries" }), HttpStatusCode.OK);
        Assert.Equal(["0.1", "0.3"], Of(now, "hot-rate"));

        // Removed, there is no such report, whatever revision is said. Saved again under the same ID, it goes on from
        // its history, so that no revision anyone read before is the one it is at.
        Assert.Equal(HttpStatusCode.NoContent, (await own.Client.DeleteAsync($"{Path}/{Id}?basedOn=2")).StatusCode);
        await AssertProblemAsync(await PageAsync(consumer, new { report = Id, revision = 2, query = "geography", node = "countries" }), HttpStatusCode.NotFound);
        Assert.Equal(4, (await ReadAsync(await PutAsync(own.Client, Report()), HttpStatusCode.OK))["revision"]!.GetValue<int>());
        await ChangedAsync(new { report = Id, revision = 1, query = "geography", node = "countries" }, 1, 4);
        await ChangedAsync(new { report = Id, revision = 2, query = "geography", node = "states", ancestors = new[] { us }, version }, 2, 4);
        var back = await ReadAsync(await PageAsync(consumer, new { report = Id, revision = 4, query = "geography", node = "countries" }), HttpStatusCode.OK);
        Assert.Equal(["0.2", "0.6"], Of(back, "hot-rate"));

        // A definition that is not saved is read as before, and says no revision.
        var unsaved = await ReadAsync(await PageAsync(consumer, new { definition = again, query = "geography", node = "countries" }), HttpStatusCode.OK);
        Assert.Equal(["0.1", "0.3"], Of(unsaved, "hot-rate"));
    }

    [Fact]
    public async Task AReportIsSavedOnlyUnderTheIdItsDefinitionSaysSoThatWhatIsWrittenForOneIsNeverSavedOverAnother()
    {
        var (own, _) = await StartAsync();
        await using var disposal = own;
        var client = own.Client;
        var other = Report(report =>
        {
            report["id"] = "other-calls";
            report["title"] = "Other calls";
        });

        // Two reports at the same revision, so that the revision alone tells nothing of which one was read.
        await ReadAsync(await PutAsync(client, Report()), HttpStatusCode.OK);
        await ReadAsync(await PutAsync(client, other), HttpStatusCode.OK);
        async Task<string> KeptAsync() =>
            (await ReadAsync(await client.GetAsync($"{Path}/{Id}"), HttpStatusCode.OK)).ToJsonString()
            + (await ReadAsync(await client.GetAsync($"{Path}/other-calls"), HttpStatusCode.OK)).ToJsonString()
            + (await ReadAsync(await client.GetAsync($"{Path}/{Id}/history"), HttpStatusCode.OK)).ToJsonString()
            + (await ReadAsync(await client.GetAsync($"{Path}/other-calls/history"), HttpStatusCode.OK)).ToJsonString();
        var before = await KeptAsync();

        // The one that was opened is named by the address. A definition of the other is refused there, whatever revision it says.
        var changed = Report(report =>
        {
            report["id"] = "other-calls";
            report["title"] = "Written while the first was open";
        });
        await AssertProblemAsync(await PutAsync(client, changed, basedOn: 1, id: Id), HttpStatusCode.BadRequest, "The definition is of 'other-calls', and the address names 'call-performance'");
        await AssertProblemAsync(await PutAsync(client, changed, id: Id), HttpStatusCode.BadRequest, "the address names 'call-performance'");
        Assert.Equal(before, await KeptAsync());
    }

    // The period a report declares

    private static JsonObject March(int from, int through) =>
        new() { ["period"] = new JsonObject { ["from"] = $"2026-03-{from:00}", ["through"] = $"2026-03-{through:00}" } };

    /// <summary>A request for a page of a source, a kept report at a revision or a definition that is not saved, with what is set.</summary>
    private static JsonObject Asked(
        JsonObject source, string query, string node, JsonNode? values = null, JsonNode?[]? under = null, string? version = null, int? offset = null, int? limit = null)
    {
        var request = source.DeepClone().AsObject();
        request["query"] = query;
        request["node"] = node;
        foreach (var (name, value) in new (string, JsonNode?)[]
                 {
                     ("values", values?.DeepClone()), ("ancestors", under is null ? null : new JsonArray([.. under.Select(row => row?.DeepClone())])),
                     ("version", version), ("offset", offset), ("limit", limit),
                 })
        {
            if (value is not null)
            {
                request[name] = value;
            }
        }

        return request;
    }

    private static JsonObject Under(JsonNode page, string label) => new()
    {
        ["node"] = page["node"]!.GetValue<string>(),
        ["identity"] = page["rows"]!.AsArray().Single(row => row!["values"]!["label"]!.GetValue<string>() == label)!["identity"]!.DeepClone(),
    };

    /// <summary>The rows of a page as text: each as its label, its calls, its hot leads, and the shares asked for, as they were sent.</summary>
    private static string[] Rows(JsonNode page, params string[] shares) => page["rows"]!.AsArray()
        .Select(row => string.Join(" ", new[] { "label", "calls", "hot" }.Concat(shares).Select(output => row!["values"]![output]?.ToString() ?? "none")))
        .ToArray();

    [Fact]
    public async Task ThePeriodAReportDeclaresNarrowsItsPagesAsWhoeverReadsItSetsForAKeptReportAndOneThatIsNotSavedAlike()
    {
        var (own, database) = await StartAsync();
        await using var disposal = own;
        await SeedAsync(own, database);
        var consumer = await own.SignedInAsAsync(UserRole.Consumer, "carla");

        // Whoever is signed in saves a report that declares a period. It is kept in version 2 of the format, as it was written.
        var saved = await ReadAsync(await PutAsync(consumer, CallReport.Dated()), HttpStatusCode.OK);
        Assert.Equal(1, saved["revision"]!.GetValue<int>());
        var kept = await (await consumer.GetAsync($"{Path}/{Id}")).Content.ReadAsStringAsync();
        var history = await (await consumer.GetAsync($"{Path}/{Id}/history")).Content.ReadAsStringAsync();
        Assert.True(JsonNode.DeepEquals(CallReport.Dated(), JsonNode.Parse(kept)!["definition"]));
        Assert.True(JsonNode.Parse(kept)!["holds"]!.GetValue<bool>());

        async Task<JsonNode> ReadPageAsync(JsonObject request) => await ReadAsync(await PageAsync(consumer, request), HttpStatusCode.OK);

        foreach (var source in new[]
                 {
                     new JsonObject { ["report"] = Id, ["revision"] = 1 },
                     new JsonObject { ["definition"] = CallReport.Dated(report => report["id"] = "not-saved") },
                 })
        {
            // Nothing set, by no values and by values that say nothing: all ten calls.
            foreach (var none in new JsonNode?[] { null, new JsonObject() })
            {
                Assert.Equal(["10"], Of(await ReadPageAsync(Asked(source, "overview", "summary", none)), "calls"));
                var all = await ReadPageAsync(Asked(source, "geography", "countries", none));
                Assert.Equal(["CA 5 1 0.2", "US 5 3 0.6"], Rows(all, "hot-rate"));
                Assert.Equal(
                    ["MA 3 1 0.6", "NH 2 2 0.4"],
                    Rows(await ReadPageAsync(Asked(source, "geography", "states", none, [Under(all, "US")], all["version"]!.GetValue<string>())), "share-of-parent"));
            }

            // The 2nd to the 6th of March, both days taken: the number and the table are narrowed alike.
            var period = March(2, 6);
            Assert.Equal(["5"], Of(await ReadPageAsync(Asked(source, "overview", "summary", period)), "calls"));
            var countries = await ReadPageAsync(Asked(source, "geography", "countries", period));
            Assert.Equal(["CA 1 1 1", "US 4 2 0.5"], Rows(countries, "hot-rate"));
            var version = countries["version"]!.GetValue<string>();

            // The United States opened, and New Hampshire under it: each state has half of the calls of its country in the period.
            var states = await ReadPageAsync(Asked(source, "geography", "states", period, [Under(countries, "US")], version));
            Assert.Equal(["MA 2 0 0 0.5", "NH 2 2 1 0.5"], Rows(states, "hot-rate", "share-of-parent"));
            var calls = await ReadPageAsync(Asked(
                source, "geography", "calls", period, [Under(countries, "US"), Under(states, "NH")], states["version"]!.GetValue<string>()));
            Assert.Equal(["4", "5"], Of(calls, "call-id"));
            Assert.Equal(["hot", "hot"], Of(calls, "status"));

            // A page of one row: its share is of the country in the period, not of what the page shows.
            var second = await ReadPageAsync(Asked(source, "geography", "states", period, [Under(countries, "US")], version, offset: 1, limit: 1));
            Assert.Equal(["NH 2 2 1 0.5"], Rows(second, "hot-rate", "share-of-parent"));

            // One day: call 6, to Ontario. And a period no call was placed in: zero, and a table that is read and has no rows.
            Assert.Equal(["1"], Of(await ReadPageAsync(Asked(source, "overview", "summary", March(6, 6))), "calls"));
            var onTheSixth = await ReadPageAsync(Asked(source, "geography", "countries", March(6, 6)));
            Assert.Equal(["CA 1 1 1"], Rows(onTheSixth, "hot-rate"));
            var inCanada = await ReadPageAsync(Asked(source, "geography", "states", March(6, 6), [Under(onTheSixth, "CA")]));
            Assert.Equal(["ON 1 1 1 1"], Rows(inCanada, "hot-rate", "share-of-parent"));
            Assert.Equal(["6"], Of(await ReadPageAsync(Asked(source, "geography", "calls", March(6, 6), [Under(onTheSixth, "CA"), Under(inCanada, "ON")])), "call-id"));
            Assert.Equal(["0"], Of(await ReadPageAsync(Asked(source, "overview", "summary", March(11, 12))), "calls"));
            Assert.Empty((await ReadPageAsync(Asked(source, "geography", "countries", March(11, 12))))["rows"]!.AsArray());

            // A row that was read under one period is not opened under another, or once the period is cleared: the page says so.
            foreach (var other in new JsonNode?[] { March(6, 6), null })
            {
                var stale = await ReadAsync(
                    await PageAsync(consumer, Asked(source, "geography", "states", other, [Under(countries, "US")], version)), HttpStatusCode.Conflict);
                Assert.Equal("StaleRequest", stale["code"]!.GetValue<string>());
            }

            // Without the mark of the page above, a row the new period leaves no calls for is no row any more.
            var gone = await ReadAsync(
                await PageAsync(consumer, Asked(source, "geography", "states", March(6, 6), [Under(countries, "US")])), HttpStatusCode.Conflict);
            Assert.Equal("PathNotFound", gone["code"]!.GetValue<string>());
        }

        // Nothing anyone set is kept: the report and its history are what they were, to the letter.
        Assert.Equal(kept, await (await consumer.GetAsync($"{Path}/{Id}")).Content.ReadAsStringAsync());
        Assert.Equal(history, await (await consumer.GetAsync($"{Path}/{Id}/history")).Content.ReadAsStringAsync());
        Assert.DoesNotContain("2026-03", kept + history, StringComparison.Ordinal);

        // A period that narrows the table alone leaves the number the count of all calls, whatever is set.
        var tableOnly = new JsonObject { ["definition"] = CallReport.Dated(report => report["parameters"]![0]!["bindings"]!.AsArray().RemoveAt(0)) };
        Assert.Equal(["10"], Of(await ReadPageAsync(Asked(tableOnly, "overview", "summary", March(2, 6))), "calls"));
        Assert.Equal(["CA 1 1", "US 4 2"], Rows(await ReadPageAsync(Asked(tableOnly, "geography", "countries", March(2, 6)))));

        // A page of a revision the report is no longer at is refused with a period set as without.
        await ReadAsync(await PutAsync(own.Client, CallReport.Dated(report => report["title"] = "How the calls went"), basedOn: 1), HttpStatusCode.OK);
        var moved = await ReadAsync(
            await PageAsync(consumer, Asked(new() { ["report"] = Id, ["revision"] = 1 }, "overview", "summary", March(2, 6))), HttpStatusCode.Conflict);
        Assert.Equal("ReportRevisionChanged", moved["code"]!.GetValue<string>());
        Assert.Equal(["5"], Of(await ReadPageAsync(Asked(new() { ["report"] = Id, ["revision"] = 2 }, "overview", "summary", March(2, 6))), "calls"));
    }

    [Fact]
    public async Task ValuesThatAreNotOfTheReportOrNotWrittenAsTwoDaysAreRefusedBeforeAnythingIsRead()
    {
        var (own, database) = await StartAsync();
        await using var disposal = own;
        await SeedAsync(own, database);
        await ReadAsync(await PutAsync(own.Client, CallReport.Dated()), HttpStatusCode.OK);
        await ReadAsync(await PutAsync(own.Client, Report(report => report["id"] = "undated")), HttpStatusCode.OK);
        var consumer = await own.SignedInAsAsync(UserRole.Consumer, "carla");
        var dated = new JsonObject { ["report"] = Id, ["revision"] = 1 };
        var undated = new JsonObject { ["report"] = "undated", ["revision"] = 1 };

        async Task RefusedAsync(JsonObject source, string values, params (string Code, string Path)[] expected)
        {
            foreach (var query in new[] { ("overview", "summary"), ("geography", "countries") })
            {
                var request = Asked(source, query.Item1, query.Item2).ToJsonString();
                var written = new StringContent($"{request[..^1]},\"values\":{values}}}", System.Text.Encoding.UTF8, "application/json");
                var answer = await ReadAsync(await consumer.PostAsync($"{Path}/pages", written), HttpStatusCode.BadRequest);
                Assert.Equal(expected, Errors(answer));
                Assert.All(answer["errors"]!.AsArray(), error => Assert.StartsWith("$.values", error!["path"]!.GetValue<string>(), StringComparison.Ordinal));
            }
        }

        // Not values at all, and a value that is none: nothing set is said by leaving it out.
        await RefusedAsync(dated, "null", ("InvalidValue", "$.values"));
        await RefusedAsync(dated, "[]", ("InvalidValue", "$.values"));
        await RefusedAsync(dated, """{"period":null}""", ("InvalidValue", "$.values.period"));
        await RefusedAsync(dated, """{"period":"2026-03-02"}""", ("InvalidValue", "$.values.period"));

        // A period says both of its days, each a day of the calendar and nothing more, and does not end before it starts.
        await RefusedAsync(dated, """{"period":{"from":"2026-03-02"}}""", ("MissingProperty", "$.values.period.through"));
        await RefusedAsync(dated, """{"period":{"from":"2026-03-02","through":null}}""", ("InvalidValue", "$.values.period.through"));
        await RefusedAsync(dated, """{"period":{"from":"2026-03-02T00:00:00","through":"2026-03-06"}}""", ("InvalidDate", "$.values.period.from"));
        await RefusedAsync(dated, """{"period":{"from":"2026-03-02","through":"2026-03-06Z"}}""", ("InvalidDate", "$.values.period.through"));
        await RefusedAsync(dated, """{"period":{"from":"2026-02-30","through":"2026-03-06"}}""", ("InvalidDate", "$.values.period.from"));
        await RefusedAsync(dated, """{"period":{"from":"2026-03-06","through":"2026-03-02"}}""", ("ReversedRange", "$.values.period"));

        // A parameter the report does not declare, and one said twice.
        await RefusedAsync(dated, """{"region":{"from":"2026-03-02","through":"2026-03-06"}}""", ("UnknownParameter", "$.values.region"));
        await RefusedAsync(
            dated, """{"period":{"from":"2026-03-02","through":"2026-03-06"},"period":{"from":"2026-03-01","through":"2026-03-10"}}""",
            ("DuplicateProperty", "$.values.period"));

        // Nothing in a value says what to narrow by or how: not a field, not a condition, not what a person may see.
        await RefusedAsync(
            dated, """{"period":{"from":"2026-03-02","through":"2026-03-06","field":"status","condition":"equals(status, \"hot\")"}}""",
            ("UnknownProperty", "$.values.period.field"), ("UnknownProperty", "$.values.period.condition"));
        await RefusedAsync(
            dated, """{"restrictions":[{"id":"mine","entity":"call","condition":"equals(status, \"hot\")"}]}""", ("InvalidValue", "$.values.restrictions[0]"));
        foreach (var beside in new[] { "restrictions", "filters", "context" })
        {
            var request = Asked(dated, "overview", "summary", March(2, 6));
            request[beside] = new JsonArray();
            await AssertProblemAsync(await PageAsync(consumer, request), HttpStatusCode.BadRequest, "is not for a request to say");
        }

        // A report of version 1 declares no parameter: it takes no value by any name, and values that say nothing are nothing set.
        await RefusedAsync(undated, """{"period":{"from":"2026-03-02","through":"2026-03-06"}}""", ("UnknownParameter", "$.values.period"));
        Assert.Equal(["10"], Of(await ReadAsync(await PageAsync(consumer, Asked(undated, "overview", "summary", new JsonObject())), HttpStatusCode.OK), "calls"));

        // The same holds for a definition that is not saved.
        var unsaved = new JsonObject { ["definition"] = CallReport.Dated(report => report["id"] = "not-saved") };
        await RefusedAsync(unsaved, """{"period":{"from":"2026-03-06","through":"2026-03-02"}}""", ("ReversedRange", "$.values.period"));
        await RefusedAsync(unsaved, """{"region":{"from":"2026-03-02","through":"2026-03-06"}}""", ("UnknownParameter", "$.values.region"));

        // With the table of the calls gone, a page that is asked for rightly says that the data is not there. One that is
        // asked for wrongly is still told what is wrong with the request, as before: it never came to reading anything.
        await Api.ExecuteAsync("DROP TABLE reference.call", database);
        var unread = await ReadAsync(await PageAsync(consumer, Asked(dated, "overview", "summary", March(2, 6))), HttpStatusCode.Conflict);
        Assert.Equal("NotBound", unread["code"]!.GetValue<string>());
        await RefusedAsync(dated, """{"period":{"from":"2026-03-06","through":"2026-03-02"}}""", ("ReversedRange", "$.values.period"));
        await RefusedAsync(dated, """{"period":{"from":"soon","through":"2026-03-02"}}""", ("InvalidDate", "$.values.period.from"));
    }

    [Fact]
    public async Task AQueryWhosePeriodNoLongerFindsItsFieldIsNotReadWhetherOrNotAPeriodIsSetAndTheOthersAre()
    {
        var (own, database) = await StartAsync();
        await using var disposal = own;
        await SeedAsync(own, database);
        var consumer = await own.SignedInAsAsync(UserRole.Consumer, "carla");

        // The period narrows the table alone.
        var report = CallReport.Dated(dated => dated["parameters"]![0]!["bindings"]!.AsArray().RemoveAt(0));
        await ReadAsync(await PutAsync(own.Client, report), HttpStatusCode.OK);
        var source = new JsonObject { ["report"] = Id, ["revision"] = 1 };
        Assert.Equal(
            ["CA 1 1", "US 4 2"], Rows(await ReadAsync(await PageAsync(consumer, Asked(source, "geography", "countries", March(2, 6))), HttpStatusCode.OK)));

        // The model moves on: a call no longer says the day it was placed on. The report is still there, and says what its period no longer finds.
        await CallReport.ForgetTheDayAsync(own);
        var kept = await ReadAsync(await consumer.GetAsync($"{Path}/{Id}"), HttpStatusCode.OK);
        Assert.Equal((1, false), (kept["revision"]!.GetValue<int>(), kept["holds"]!.GetValue<bool>()));
        Assert.Equal([("UnknownBindingField", "$.parameters[0].bindings[0].field")], Errors(kept));
        Assert.True(JsonNode.DeepEquals(report, kept["definition"]), "The report is kept as it was saved, to be put right.");

        // The table is not read: not with a period set, and not without one, which would show every call as if the report said so.
        foreach (var values in new JsonNode?[] { null, new JsonObject(), March(2, 6) })
        {
            foreach (var request in new[]
                     {
                         Asked(source, "geography", "countries", values),
                         Asked(new() { ["definition"] = report.DeepClone() }, "geography", "countries", values),
                     })
            {
                var refused = await ReadAsync(await PageAsync(consumer, request), HttpStatusCode.Conflict);
                Assert.Equal("ParameterNotBound", refused["code"]!.GetValue<string>());
                Assert.Equal([("UnknownBindingField", "$.parameters[0].bindings[0].field")], Errors(refused));
                Assert.Equal("geography", refused["errors"]![0]!["query"]!.GetValue<string>());
                Assert.Contains("is bound to field 'placed-on' of entity 'call'", refused["errors"]![0]!["message"]!.GetValue<string>(), StringComparison.Ordinal);
                Assert.Null(refused["rows"]);
            }

            // The number is bound to nothing, and is read as ever.
            Assert.Equal(["10"], Of(await ReadAsync(await PageAsync(consumer, Asked(source, "overview", "summary", values)), HttpStatusCode.OK), "calls"));
        }

        // Saved as it is, it is refused. With the period taken out, it is the next revision, and is read whole.
        await ReadAsync(await PutAsync(own.Client, report, basedOn: 1), HttpStatusCode.BadRequest);
        var putRight = CallReport.Dated(dated => dated["parameters"] = new JsonArray());
        Assert.Equal(2, (await ReadAsync(await PutAsync(own.Client, putRight, basedOn: 1), HttpStatusCode.OK))["revision"]!.GetValue<int>());
        Assert.Equal(
            ["CA 5 1", "US 5 3"],
            Rows(await ReadAsync(await PageAsync(consumer, Asked(new() { ["report"] = Id, ["revision"] = 2 }, "geography", "countries")), HttpStatusCode.OK)));
    }

    // What a row has of the members it leads to

    [Fact]
    public async Task AReportOverWhatCustomersHaveOfTheirOrdersIsCheckedPreviewedAndSavedAsAnyOtherIs()
    {
        // The customers and the orders the core's tests keep, and a report whose one table is the query kept with them.
        var connection = await Api.CreateDatabaseAsync();
        await using var own = await Api.StartApiAsync(connection);
        await ReadAsync(await own.Client.PostAsync("/api/administration/database/setup", null), HttpStatusCode.OK);
        await CustomerOrders.DefineAsync(own);
        await CustomerOrders.SeedAsync(Api, own, new NpgsqlConnectionStringBuilder(connection).Database!);
        var consumer = await own.SignedInAsAsync(UserRole.Consumer, "carla");
        var report = CustomerOrders.Report();

        // Checked without being saved, it holds, and what its query gives is told with it: the spend of a customer is
        // what all its orders say of their amounts, and how many open orders it has is never nothing.
        var holds = await ReadAsync(await consumer.PostAsJsonAsync($"{Path}/describe", new { definition = report }), HttpStatusCode.OK);
        Assert.True(holds["holds"]!.GetValue<bool>());
        Assert.Empty(holds["errors"]!.AsArray());
        var columns = holds["queries"]![0]!["description"]!["root"]!["columns"]!.AsArray();
        JsonNode Column(string id) => columns.Single(column => column!["id"]!.GetValue<string>() == id)!;
        Assert.Equal(
            ("orders", "total-amount", "order"),
            (Column("spend")["related"]!["through"]!.GetValue<string>(), Column("spend")["related"]!["attribute"]!.GetValue<string>(),
                Column("spend")["related"]!["members"]!["entity"]!.GetValue<string>()));
        Assert.Equal(("open-orders", false), (
            Column("open-orders")["related"]!["through"]!.GetValue<string>(), Column("open-orders")["nullable"]!.GetValue<bool>()));

        // The preview is the page of a definition that is not saved: a row for each customer, Edsger with no order and
        // nothing that his orders come to.
        var preview = await ReadAsync(await PageAsync(consumer, new { definition = report, query = "customers", node = "customers" }), HttpStatusCode.OK);
        Assert.Equal(["Ada", "Grace", "Edsger"], Of(preview, "name"));
        Assert.Equal(["3", "1", "0"], Of(preview, "orders"));
        Assert.Equal(["50", "5", null], Of(preview, "spend"));
        Assert.Equal(["2", "1", "0"], Of(preview, "open-orders"));
        Assert.Equal(["30", "5", null], Of(preview, "open-amount"));
        Assert.Empty((await ReadAsync(await consumer.GetAsync(Path), HttpStatusCode.OK)).AsArray());

        // Saved by the same reader, its page is the page the preview showed.
        Assert.Equal(1, (await ReadAsync(await PutAsync(consumer, report), HttpStatusCode.OK))["revision"]!.GetValue<int>());
        var saved = await ReadAsync(
            await PageAsync(consumer, new { report = "customer-orders", revision = 1, query = "customers", node = "customers" }), HttpStatusCode.OK);
        Assert.True(JsonNode.DeepEquals(preview["rows"], saved["rows"]), "The saved report shows the rows its preview showed.");
        Assert.True((await ReadAsync(await consumer.GetAsync($"{Path}/customer-orders"), HttpStatusCode.OK))["holds"]!.GetValue<bool>());
    }

    [Fact]
    public async Task AReportShowsWhatAFormulaOfTotalsSaysAndIsNarrowedByAConditionAFieldWorksOut()
    {
        var connection = await Api.CreateDatabaseAsync();
        await using var own = await Api.StartApiAsync(connection);
        await ReadAsync(await own.Client.PostAsync("/api/administration/database/setup", null), HttpStatusCode.OK);
        await CustomerOrders.DefineAsync(own);
        await CustomerOrders.SeedAsync(Api, own, new NpgsqlConnectionStringBuilder(connection).Database!);
        var consumer = await own.SignedInAsAsync(UserRole.Consumer, "carla");

        // One condition, said once as a field of an order: whether twice its amount is more than fifteen. It narrows a
        // query as its filter, and says which orders the large orders of a customer are, as the filter of the field
        // that leads to them. All orders say what an order comes to on average, and whether there is more than one.
        var semantic = new SemanticController(own.Sql);
        var model = (await semantic.GetAsync()).Model;
        var (customers, orders) = (model.FindByPlural("customers")!, model.FindByPlural("orders")!);
        await semantic.SaveAsync(orders with
        {
            EntityAttributeFields =
            [
                .. orders.EntityAttributeFields,
                new() { Id = "is-large", Kind = ValueKind.Boolean, Expression = ExpressionText.Read("greater-than(multiply(amount, 2), 15)") },
            ],
            PopulationAttributeFields =
            [
                .. orders.PopulationAttributeFields,
                new() { Id = "mean-amount", Kind = ValueKind.Number, Expression = ExpressionText.Read("divide(total-amount, order-count)") },
                new() { Id = "is-busy", Kind = ValueKind.Boolean, Expression = ExpressionText.Read("greater-than(order-count, 1)") },
            ],
        });
        await semantic.SaveAsync(customers with
        {
            EntityPopulationFields =
            [
                .. customers.EntityPopulationFields,
                new() { Id = "large-orders", Target = "orders", Expression = ExpressionText.Read("orders.where(is-large)") },
            ],
        });

        var report = JsonNode.Parse(
            """
            {
              "schemaVersion": 1,
              "id": "large-orders",
              "title": "Large orders",
              "queries": [
                {
                  "id": "by-status",
                  "query": {
                    "root": {
                      "id": "statuses", "kind": "aggregate", "source": { "population": "orders" }, "filter": "is-large",
                      "segments": [{ "id": "status", "segment": "status" }],
                      "attributes": [
                        { "id": "orders", "attribute": "order-count" }, { "id": "mean", "attribute": "mean-amount" },
                        { "id": "busy", "attribute": "is-busy" }
                      ]
                    }
                  }
                },
                {
                  "id": "customers",
                  "query": {
                    "root": {
                      "id": "customers", "kind": "members", "source": { "population": "customers" },
                      "fields": [
                        { "id": "name", "path": "name" }, { "id": "large", "path": "large-orders.order-count" },
                        { "id": "large-mean", "path": "large-orders.mean-amount" }
                      ]
                    }
                  }
                }
              ],
              "root": {
                "id": "body", "kind": "flow",
                "children": [
                  {
                    "id": "statuses", "kind": "table", "title": "Large orders by status", "query": "by-status",
                    "levels": [{ "node": "statuses", "columns": [
                      { "output": "status", "label": "Status" }, { "output": "orders", "label": "Orders", "format": "integer" },
                      { "output": "mean", "label": "Average" }, { "output": "busy", "label": "More than one" }
                    ] }]
                  },
                  {
                    "id": "customers", "kind": "table", "title": "Customers", "query": "customers",
                    "levels": [{ "node": "customers", "columns": [
                      { "output": "name", "label": "Customer" }, { "output": "large", "label": "Large orders", "format": "integer" },
                      { "output": "large-mean", "label": "Average large order" }
                    ] }]
                  }
                ]
              }
            }
            """)!.AsObject();

        // Checked without being saved, it holds, and each output is of the kind its attribute declares.
        var holds = await ReadAsync(await consumer.PostAsJsonAsync($"{Path}/describe", new { definition = report }), HttpStatusCode.OK);
        Assert.True(holds["holds"]!.GetValue<bool>(), holds.ToJsonString());
        Assert.Equal(
            [("status", "text"), ("orders", "integer"), ("mean", "number"), ("busy", "boolean")],
            holds["queries"]![0]!["description"]!["root"]!["columns"]!.AsArray()
                .Select(column => (column!["id"]!.GetValue<string>(), column["kind"]!.GetValue<string>())));

        // Three orders are large: two open ones that come to thirty, and one that shipped. The others are in no row.
        var statuses = await ReadAsync(await PageAsync(consumer, new { definition = report, query = "by-status", node = "statuses" }), HttpStatusCode.OK);
        Assert.Equal(["open", "shipped"], Of(statuses, "status"));
        Assert.Equal(["2", "1"], Of(statuses, "orders"));
        Assert.Equal(["15", "20"], Of(statuses, "mean"));
        Assert.Equal(["true", "false"], Of(statuses, "busy"));

        // The same condition says which orders of a customer are its large ones: all three of Ada's, and none of the
        // others', whose average is then nothing.
        var listed = await ReadAsync(await PageAsync(consumer, new { definition = report, query = "customers", node = "customers" }), HttpStatusCode.OK);
        Assert.Equal(["Ada", "Grace", "Edsger"], Of(listed, "name"));
        Assert.Equal(["3", "0", "0"], Of(listed, "large"));
        Assert.Equal(["16.6666666667", null, null], Of(listed, "large-mean"));

        // Saved, it shows the rows its preview showed.
        Assert.Equal(1, (await ReadAsync(await PutAsync(consumer, report), HttpStatusCode.OK))["revision"]!.GetValue<int>());
        var saved = await ReadAsync(
            await PageAsync(consumer, new { report = "large-orders", revision = 1, query = "by-status", node = "statuses" }), HttpStatusCode.OK);
        Assert.True(JsonNode.DeepEquals(statuses["rows"], saved["rows"]), "The saved report shows the rows its preview showed.");
    }
}
