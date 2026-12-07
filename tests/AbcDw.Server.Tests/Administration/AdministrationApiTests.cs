using System.Net;
using System.Text.Json.Nodes;
using Npgsql;
using Xunit;

namespace AbcDw.Server.Tests;

/// <summary>Reading how a deployment is set up, and creating the schemas its database lacks, through the API.</summary>
public sealed class AdministrationApiTests(ApiFixture api) : ApiTests(api)
{
    private static readonly string[] Schemas =
        ["transform", "warehouse", "reference", "ontology", "mapping", "data_source_registry"];

    private static async Task<JsonNode> GetAsync(HttpClient client, string path) =>
        await ReadAsync(await client.GetAsync(path), HttpStatusCode.OK);

    private static async Task<JsonNode> PostAsync(HttpClient client, string path) =>
        await ReadAsync(await client.PostAsync(path, null), HttpStatusCode.OK);

    private static string[] Texts(JsonNode? array) => array!.AsArray().Select(item => item!.GetValue<string>()).ToArray();

    /// <summary>An API over an empty database of its own.</summary>
    private async Task<TestApi> StartApiOverNewDatabaseAsync() =>
        await Api.StartApiAsync(await Api.CreateDatabaseAsync());

    [Fact]
    public async Task DatabaseSaysWhereTheSettingsPointAndWhichSchemasItIsToHold()
    {
        var settings = new NpgsqlConnectionStringBuilder(await Api.CreateDatabaseAsync());
        await using var own = await Api.StartApiAsync(settings.ConnectionString);

        var database = await GetAsync(own.Client, "/api/administration/database");

        Assert.Equal("PostgreSQL", database["engine"]!.GetValue<string>());
        Assert.Equal("AbcDw", database["name"]!.GetValue<string>());
        Assert.Equal($"{settings.Host}:{settings.Port}", database["server"]!.GetValue<string>());
        Assert.Equal(settings.Database, database["database"]!.GetValue<string>());
        Assert.Equal(settings.Username, database["user"]!.GetValue<string>());

        var schemas = database["schemas"]!.AsArray();
        Assert.Equal(Schemas, schemas.Select(schema => schema!["name"]!.GetValue<string>()));
        Assert.Equal(
            ["Warehouse", "Warehouse", "Warehouse", "Catalog", "Catalog", "Catalog"],
            schemas.Select(schema => schema!["group"]!.GetValue<string>()));
        Assert.All(schemas, schema => Assert.False(string.IsNullOrWhiteSpace(schema!["holds"]!.GetValue<string>())));
    }

    [Fact]
    public async Task NoAnswerShowsThePassword()
    {
        Assert.Contains(ApiFixture.Password, Api.ConnectionString);

        foreach (var path in new[] { "/api/administration/database", "/api/administration/database/state" })
        {
            var body = await (await Client.GetAsync(path)).Content.ReadAsStringAsync();

            Assert.DoesNotContain(ApiFixture.Password, body);
            Assert.DoesNotContain("password", body, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task ANewDatabaseLacksEverySchemaUntilTheyAreCreated()
    {
        await using var own = await StartApiOverNewDatabaseAsync();

        var before = await GetAsync(own.Client, "/api/administration/database/state");
        Assert.True(before["answers"]!.GetValue<bool>());
        Assert.Null(before["error"]);
        Assert.Matches(@"^\d+\.\d+", before["version"]!.GetValue<string>());
        Assert.Equal(Schemas, Texts(before["missingSchemas"]));

        var created = await PostAsync(own.Client, "/api/administration/database/schemas");
        Assert.True(created["answers"]!.GetValue<bool>());
        Assert.Empty(Texts(created["missingSchemas"]));

        var after = await GetAsync(own.Client, "/api/administration/database/state");
        Assert.Empty(Texts(after["missingSchemas"]));
        foreach (var schema in Schemas)
        {
            Assert.True(await own.Sql.QueryAsync(new SchemaExistsQuery(schema)));
        }
    }

    [Fact]
    public async Task PreviewShowsTheSchemasThatWouldBeCreatedAndCreatesNone()
    {
        await using var own = await StartApiOverNewDatabaseAsync();
        await own.Sql.ExecuteAsync(new CreateSchemaCommand("warehouse"));
        await own.Sql.ExecuteAsync(new CreateSchemaCommand("mapping"));
        string[] missing = ["transform", "reference", "ontology", "data_source_registry"];

        var preview = await PostAsync(own.Client, "/api/administration/database/schemas?preview=true");

        Assert.True(preview["wouldSucceed"]!.GetValue<bool>());
        Assert.Null(preview["failureReason"]);
        Assert.Empty(preview["warnings"]!.AsArray());
        Assert.Equal(
            missing.Select(schema => $"Create schema {schema} if it does not exist"),
            preview["steps"]!.AsArray().Select(step => step!["description"]!.GetValue<string>()));
        Assert.All(preview["steps"]!.AsArray(), step => Assert.NotEmpty(step!["statements"]!.AsArray()));

        var state = await GetAsync(own.Client, "/api/administration/database/state");
        Assert.Equal(missing, Texts(state["missingSchemas"]));
    }

    [Fact]
    public async Task CreatingSchemasAgainChangesNothing()
    {
        await using var own = await StartApiOverNewDatabaseAsync();
        await PostAsync(own.Client, "/api/administration/database/schemas");

        var preview = await PostAsync(own.Client, "/api/administration/database/schemas?preview=true");
        var again = await PostAsync(own.Client, "/api/administration/database/schemas");

        Assert.True(preview["wouldSucceed"]!.GetValue<bool>());
        Assert.Empty(preview["steps"]!.AsArray());
        Assert.Empty(Texts(again["missingSchemas"]));
    }

    [Fact]
    public async Task ADatabaseThatDoesNotAnswerIsReportedWithWhereItsSettingsPoint()
    {
        await using var own = await Api.StartApiAsync(ApiFixture.UnreachableConnectionString);

        // What the settings say is known without asking the database.
        var database = await GetAsync(own.Client, "/api/administration/database");
        Assert.Equal("127.0.0.1:1", database["server"]!.GetValue<string>());
        Assert.Equal("nowhere", database["database"]!.GetValue<string>());
        Assert.Equal("nobody", database["user"]!.GetValue<string>());

        var state = await GetAsync(own.Client, "/api/administration/database/state");
        Assert.False(state["answers"]!.GetValue<bool>());
        Assert.False(string.IsNullOrWhiteSpace(state["error"]!.GetValue<string>()));
        Assert.Null(state["version"]);
        Assert.Empty(Texts(state["missingSchemas"]));

        await AssertProblemAsync(
            await own.Client.PostAsync("/api/administration/database/schemas", null), HttpStatusCode.Conflict);
        await AssertProblemAsync(
            await own.Client.PostAsync("/api/administration/database/schemas?preview=true", null),
            HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task AnAddressUnderAdministrationThatIsNotAnEndpointIsNotFound()
    {
        await AssertProblemAsync(await Client.GetAsync("/api/administration/databases/catalog"), HttpStatusCode.NotFound);
    }
}
