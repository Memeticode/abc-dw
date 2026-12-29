using System.Text.Json.Nodes;
using AbcDw.Core.Tests.Semantic;
using AbcDw.Semantic;

namespace AbcDw.Server.Tests;

/// <summary>
/// The call report the core's tests keep as a file, the model it is asked of, and the ten
/// calls of the fixture as rows of a database: what the tests of reports through the API and
/// through the agent's tools are written over.
/// </summary>
internal static class CallReport
{
    public const string Id = "call-performance";

    /// <summary>A fixture file of the core's tests, with line ends as the documents write them.</summary>
    private static string Fixture(params string[] path)
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
        {
            if (File.Exists(Path.Combine(folder.FullName, "AbcDw.slnx")))
            {
                return File.ReadAllText(Path.Combine([folder.FullName, "tests", "AbcDw.Core.Tests", .. path])).Replace("\r\n", "\n");
            }
        }

        throw new InvalidOperationException("These tests read fixture files of the solution, and no folder above the one they run in holds AbcDw.slnx.");
    }

    /// <summary>The call report as the core's tests keep it, after something of it was changed.</summary>
    public static JsonObject Definition(Action<JsonObject>? change = null) => Read("call-performance.report.json", change);

    /// <summary>
    /// The call report in version 2 of the format, as the core's tests keep it: the same
    /// report, with a period that narrows both of its queries by the day a call was placed on.
    /// </summary>
    public static JsonObject Dated(Action<JsonObject>? change = null) => Read("call-performance.v2.report.json", change);

    private static JsonObject Read(string name, Action<JsonObject>? change)
    {
        var report = JsonNode.Parse(Fixture("Reporting", "Fixtures", name))!.AsObject();
        change?.Invoke(report);
        return report;
    }

    /// <summary>
    /// Takes the day a call was placed on out of the semantic layer, as when a model moves on
    /// under a report that was saved: out of what the call is mapped to first, then out of the call.
    /// </summary>
    public static async Task ForgetTheDayAsync(TestApi own)
    {
        var semantic = new SemanticController(own.Sql);
        await semantic.SaveAsync(new PopulationMapping
        {
            Population = "calls",
            Core = new()
            {
                Dataset = new("reference", "call"),
                Fields = [new("id", new("id")), new("status", new("status")), new("duration", new("duration")), new("person", new("person_id"))],
            },
        });
        var calls = CallFixture.Calls;
        await semantic.SaveAsync(calls with { EntityAttributeFields = [.. calls.EntityAttributeFields.Where(field => field.Id != "placed-on")] });
    }

    /// <summary>Defines the people, and the calls with what is said of all calls, in the semantic layer of a database.</summary>
    public static async Task DefineAsync(TestApi own)
    {
        var semantic = new SemanticController(own.Sql);
        await semantic.SaveAsync(CallFixture.People);
        await semantic.SaveAsync(CallFixture.Calls);
    }

    /// <summary>
    /// Puts the ten calls of the fixture and the people they go to in two tables the consumer
    /// may read, and maps the two populations to them: one person for each state, and each
    /// call to the person of its state.
    /// </summary>
    public static async Task SeedAsync(ApiFixture api, TestApi own, string database)
    {
        var calls = JsonNode.Parse(Fixture("Semantic", "Query", "Fixtures", "calls-by-country.rows.json"))!["calls"]!.AsArray()
            .Select(call => (
                Id: call!["id"]!.GetValue<long>(), Country: call["country"]!.GetValue<string>(), State: call["state"]!.GetValue<string>(),
                Status: call["status"]!.GetValue<string>()))
            .ToArray();
        var places = calls.Select(call => (call.Country, call.State)).Distinct().ToList();
        await api.ExecuteAsync(
            $"""
            CREATE TABLE reference.person (id int NOT NULL PRIMARY KEY, name varchar(40), country varchar(10), state varchar(10));
            CREATE TABLE reference.call (id bigint NOT NULL PRIMARY KEY, status varchar(20), duration decimal(9, 2), placed_on date, person_id int);
            GRANT SELECT ON reference.person, reference.call TO abcdw_consumer;
            INSERT INTO reference.person VALUES {string.Join(", ", places.Select((place, at) => $"({at + 1}, 'Person of {place.State}', '{place.Country}', '{place.State}')"))};
            INSERT INTO reference.call VALUES {string.Join(", ", calls.Select(call => $"({call.Id}, '{call.Status}', {10 * call.Id}, DATE '2026-03-{call.Id:00}', {places.IndexOf((call.Country, call.State)) + 1})"))};
            """,
            database);

        static PopulationMapping Mapped(string population, string table, params (string Field, string Column)[] fields) => new()
        {
            Population = population,
            Core = new() { Dataset = new("reference", table), Fields = fields.Select(field => new FieldColumn(field.Field, new(field.Column))).ToArray() },
        };

        var semantic = new SemanticController(own.Sql);
        await semantic.SaveAsync(Mapped("people", "person", ("id", "id"), ("name", "name"), ("country", "country"), ("state", "state")));
        await semantic.SaveAsync(Mapped(
            "calls", "call", ("id", "id"), ("status", "status"), ("duration", "duration"), ("placed-on", "placed_on"), ("person", "person_id")));
    }
}
