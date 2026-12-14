using System.Net;
using System.Text.Json.Nodes;
using Npgsql;
using Xunit;

namespace AbcDw.Server.Tests;

/// <summary>Reading how a deployment is set up, and creating what its database lacks, through the API.</summary>
public sealed class AdministrationApiTests(ApiFixture api) : ApiTests(api)
{
    private static readonly string[] Schemas =
    [
        "transform", "warehouse", "reference", "validation", "ontology", "mapping", "data_source_registry",
        "transformation_registry", "validation_registry", "reference_registry",
    ];

    /// <summary>The tables of its own that AbcDw keeps in the registry of data sources.</summary>
    private static readonly string[] SourceTables =
    [
        "connection", "data_source", "data_source_database", "dataset", "dataset_column", "dataset_column_comment",
        "data_source_description", "dataset_description",
    ];

    /// <summary>The tables of its own that AbcDw keeps in the registry of transformations.</summary>
    private static readonly string[] TransformationTables =
    [
        "transformation", "transformation_change", "transformation_revision", "transformation_revision_column",
        "transformation_column", "transformation_dependency",
        "refresh_run", "refresh_execution", "transformation_publication", "refresh_cancel_request",
    ];

    /// <summary>The tables of its own that AbcDw keeps in the registry of validations.</summary>
    private static readonly string[] ValidationTables =
        ["validation", "validation_change", "validation_result", "validation_check"];

    /// <summary>The tables of its own that AbcDw keeps in the registry of reference definitions.</summary>
    private static readonly string[] ReferenceTables =
        ["reference_change", "reference_change_column", "reference_change_description", "reference_check"];

    /// <summary>The tables of its own that AbcDw keeps the ontology in.</summary>
    private static readonly string[] OntologyTables =
    [
        "object", "population", "population_parent", "relation", "rule", "rule_reference", "domain", "object_domain",
        "object_tag", "object_revision", "state",
    ];

    /// <summary>Every table of its own that AbcDw keeps, as <c>schema.name</c>, in the order they are created.</summary>
    private static readonly string[] Tables =
    [
        .. SourceTables.Select(table => $"data_source_registry.{table}"),
        .. TransformationTables.Select(table => $"transformation_registry.{table}"),
        .. ValidationTables.Select(table => $"validation_registry.{table}"),
        .. OntologyTables.Select(table => $"ontology.{table}"),
        .. ReferenceTables.Select(table => $"reference_registry.{table}"),
    ];

    private static async Task<JsonNode> GetAsync(HttpClient client, string path) =>
        await ReadAsync(await client.GetAsync(path), HttpStatusCode.OK);

    private static async Task<JsonNode> PostAsync(HttpClient client, string path) =>
        await ReadAsync(await client.PostAsync(path, null), HttpStatusCode.OK);

    private static string[] Texts(JsonNode? array) => array!.AsArray().Select(item => item!.GetValue<string>()).ToArray();

    /// <summary>The tables a state says are missing, each as <c>schema.name</c>.</summary>
    private static string[] MissingTables(JsonNode state) => state["missingTables"]!.AsArray()
        .Select(table => $"{table!["schema"]!.GetValue<string>()}.{table["name"]!.GetValue<string>()}")
        .ToArray();

    private static string[] Descriptions(JsonNode preview) => preview["steps"]!.AsArray()
        .Select(step => step!["description"]!.GetValue<string>())
        .ToArray();

    /// <summary>An API over an empty database of its own.</summary>
    private async Task<TestApi> StartApiOverNewDatabaseAsync() =>
        await Api.StartApiAsync(await Api.CreateDatabaseAsync());

    [Fact]
    public async Task DatabaseSaysWhereTheSettingsPointAndWhatItIsToHold()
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
            ["Warehouse", "Warehouse", "Warehouse", "Warehouse", "Catalog", "Catalog", "Catalog", "Catalog", "Catalog", "Catalog"],
            schemas.Select(schema => schema!["group"]!.GetValue<string>()));
        Assert.All(schemas, schema => Assert.False(string.IsNullOrWhiteSpace(schema!["holds"]!.GetValue<string>())));

        // The ontology and the four registries have tables of AbcDw's own. The other schemas hold what users define.
        Assert.Equal(OntologyTables, Texts(schemas[4]!["tables"]));
        Assert.Equal(SourceTables, Texts(schemas[6]!["tables"]));
        Assert.Equal(TransformationTables, Texts(schemas[7]!["tables"]));
        Assert.Equal(ValidationTables, Texts(schemas[8]!["tables"]));
        Assert.Equal(ReferenceTables, Texts(schemas[9]!["tables"]));
        Assert.All(
            schemas.Where((_, index) => index is < 4 or 5), schema => Assert.Empty(schema!["tables"]!.AsArray()));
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
    public async Task ANewDatabaseLacksEverySchemaAndTableUntilItIsSetUp()
    {
        await using var own = await StartApiOverNewDatabaseAsync();

        var before = await GetAsync(own.Client, "/api/administration/database/state");
        Assert.True(before["answers"]!.GetValue<bool>());
        Assert.Null(before["error"]);
        Assert.Matches(@"^\d+\.\d+", before["version"]!.GetValue<string>());
        Assert.Equal(Schemas, Texts(before["missingSchemas"]));
        Assert.Equal(Tables, MissingTables(before));

        var created = await PostAsync(own.Client, "/api/administration/database/setup");
        Assert.True(created["answers"]!.GetValue<bool>());
        Assert.Empty(Texts(created["missingSchemas"]));
        Assert.Empty(MissingTables(created));

        var after = await GetAsync(own.Client, "/api/administration/database/state");
        Assert.Empty(Texts(after["missingSchemas"]));
        Assert.Empty(MissingTables(after));
        foreach (var schema in Schemas)
        {
            Assert.True(await own.Sql.QueryAsync(new SchemaExistsQuery(schema)));
        }

        foreach (var table in Tables)
        {
            var name = table.Split('.');
            Assert.True(await own.Sql.QueryAsync(new ObjectExistsQuery(new(name[0], name[1]), SqlObjectKind.Table)));
        }
    }

    [Fact]
    public async Task PreviewShowsTheSchemasAndThenTheTablesThatWouldBeCreatedAndCreatesNone()
    {
        await using var own = await StartApiOverNewDatabaseAsync();
        await own.Sql.ExecuteAsync(new CreateSchemaCommand("warehouse"));
        await own.Sql.ExecuteAsync(new CreateSchemaCommand("mapping"));
        string[] missing =
        [
            "transform", "reference", "validation", "ontology", "data_source_registry", "transformation_registry",
            "validation_registry", "reference_registry",
        ];

        var preview = await PostAsync(own.Client, "/api/administration/database/setup?preview=true");

        Assert.True(preview["wouldSucceed"]!.GetValue<bool>());
        Assert.Null(preview["failureReason"]);
        Assert.Empty(preview["warnings"]!.AsArray());
        var descriptions = Descriptions(preview);
        Assert.Equal(
            missing.Select(schema => $"Create schema {schema} if it does not exist"), descriptions.Take(missing.Length));
        Assert.Equal(Tables.Length, descriptions.Length - missing.Length);
        Assert.All(
            Tables.Zip(descriptions.Skip(missing.Length)),
            pair => Assert.StartsWith($"Create table {pair.First} with columns ", pair.Second));
        Assert.All(preview["steps"]!.AsArray(), step => Assert.NotEmpty(step!["statements"]!.AsArray()));

        var state = await GetAsync(own.Client, "/api/administration/database/state");
        Assert.Equal(missing, Texts(state["missingSchemas"]));
        Assert.Equal(Tables.Length, MissingTables(state).Length);
    }

    /// <summary>
    /// A database that was set up before AbcDw kept a table of its own has every schema and
    /// lacks the tables. Setting it up again adds them and leaves what is there alone.
    /// </summary>
    [Fact]
    public async Task ADatabaseThatHasTheSchemasAndLacksTheTablesGetsOnlyTheTables()
    {
        await using var own = await StartApiOverNewDatabaseAsync();
        foreach (var schema in Schemas)
        {
            await own.Sql.ExecuteAsync(new CreateSchemaCommand(schema));
        }

        var kept = new SqlObjectName("reference", "currency");
        await own.Sql.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = kept,
            Columns = [new SqlColumn { Name = new("code"), DataKind = SqlDataKind.String, MaxLength = 3, IsNullable = false }],
            KeyColumns = [new("code")],
        }));

        var before = await GetAsync(own.Client, "/api/administration/database/state");
        Assert.Empty(Texts(before["missingSchemas"]));
        Assert.Equal(Tables, MissingTables(before));

        var preview = await PostAsync(own.Client, "/api/administration/database/setup?preview=true");
        Assert.True(preview["wouldSucceed"]!.GetValue<bool>());
        Assert.Equal(Tables.Length, Descriptions(preview).Length);
        Assert.All(Descriptions(preview), description => Assert.StartsWith("Create table ", description));

        var after = await PostAsync(own.Client, "/api/administration/database/setup");
        Assert.Empty(Texts(after["missingSchemas"]));
        Assert.Empty(MissingTables(after));
        Assert.True(await own.Sql.QueryAsync(new ObjectExistsQuery(kept, SqlObjectKind.Table)));
    }

    [Fact]
    public async Task SettingUpAgainChangesNothing()
    {
        await using var own = await StartApiOverNewDatabaseAsync();
        await PostAsync(own.Client, "/api/administration/database/setup");

        var preview = await PostAsync(own.Client, "/api/administration/database/setup?preview=true");
        var again = await PostAsync(own.Client, "/api/administration/database/setup");

        Assert.True(preview["wouldSucceed"]!.GetValue<bool>());
        Assert.Empty(preview["steps"]!.AsArray());
        Assert.Empty(Texts(again["missingSchemas"]));
        Assert.Empty(MissingTables(again));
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
        Assert.Empty(MissingTables(state));

        await AssertProblemAsync(
            await own.Client.PostAsync("/api/administration/database/setup", null), HttpStatusCode.Conflict);
        await AssertProblemAsync(
            await own.Client.PostAsync("/api/administration/database/setup?preview=true", null),
            HttpStatusCode.Conflict);
    }

    // What the database can connect to

    [Fact]
    public async Task ConnectionKindsSayWhetherTheyCanBeMadeAndEnablingInstallsWhatIsMissing()
    {
        await using var own = await StartApiOverNewDatabaseAsync();

        var before = (await GetAsync(own.Client, "/api/administration/database/connection-kinds")).AsArray();
        var kind = Assert.Single(before)!;
        Assert.Equal("Postgres", kind["kind"]!.GetValue<string>());
        Assert.Equal("CanBeEnabled", kind["availability"]!.GetValue<string>());
        Assert.Equal("The extension postgres_fdw is not installed in this database.", kind["reason"]!.GetValue<string>());

        // Whether the constraints and indexes of the tables it reaches can be read is told apart.
        Assert.Equal("CanBeEnabled", kind["definitions"]!.GetValue<string>());
        Assert.Equal("The extension dblink is not installed in this database.", kind["definitionsReason"]!.GetValue<string>());

        var preview = await PostAsync(own.Client, "/api/administration/database/connection-kinds/Postgres/enable?preview=true");
        Assert.True(preview["wouldSucceed"]!.GetValue<bool>());
        Assert.Equal(["Install what a link to a PostgreSQL server needs"], Descriptions(preview));
        Assert.Equal(
            ["CREATE EXTENSION IF NOT EXISTS postgres_fdw", "CREATE EXTENSION IF NOT EXISTS dblink"],
            Texts(preview["steps"]![0]!["statements"]));
        Assert.Equal(
            "CanBeEnabled",
            (await GetAsync(own.Client, "/api/administration/database/connection-kinds"))[0]!["availability"]!.GetValue<string>());

        var enabled = await PostAsync(own.Client, "/api/administration/database/connection-kinds/Postgres/enable");
        Assert.Equal("Available", enabled[0]!["availability"]!.GetValue<string>());
        Assert.Null(enabled[0]!["reason"]);
        Assert.Equal("Available", enabled[0]!["definitions"]!.GetValue<string>());
        Assert.Null(enabled[0]!["definitionsReason"]);

        var after = await GetAsync(own.Client, "/api/administration/database/connection-kinds");
        Assert.Equal(enabled.ToJsonString(), after.ToJsonString());

        // Enabling what is enabled changes nothing.
        var again = await PostAsync(own.Client, "/api/administration/database/connection-kinds/Postgres/enable?preview=true");
        Assert.Empty(again["steps"]![0]!["statements"]!.AsArray());
        await PostAsync(own.Client, "/api/administration/database/connection-kinds/Postgres/enable");
    }

    [Fact]
    public async Task AKindOfConnectionThatIsNotOneOfTheKindsCannotBeEnabled()
    {
        await AssertProblemAsync(
            await Client.PostAsync("/api/administration/database/connection-kinds/Oracle/enable", null),
            HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task ADatabaseThatDoesNotAnswerCannotSayWhatItCanConnectTo()
    {
        await using var own = await Api.StartApiAsync(ApiFixture.UnreachableConnectionString);

        await AssertProblemAsync(
            await own.Client.GetAsync("/api/administration/database/connection-kinds"), HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task AnAddressUnderAdministrationThatIsNotAnEndpointIsNotFound()
    {
        await AssertProblemAsync(await Client.GetAsync("/api/administration/databases/catalog"), HttpStatusCode.NotFound);
        await AssertProblemAsync(
            await Client.PostAsync("/api/administration/database/schemas", null), HttpStatusCode.NotFound);
    }
}
