using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Npgsql;
using Xunit;

namespace AbcDw.Server.Tests;

/// <summary>Reading how a deployment is set up, and creating what its database lacks, through the API.</summary>
public sealed class AdministrationApiTests(ApiFixture api) : ApiTests(api)
{
    /// <summary>
    /// The schemas a new database of a test lacks: every schema of AbcDw's own but the one that
    /// keeps users, which the database was given for the test to be signed in.
    /// </summary>
    private static readonly string[] Schemas =
    [
        "transform", "warehouse", "reference", "validation", "data_source_registry", "transformation_registry",
        "validation_registry", "reference_registry", "semantic_registry", "report_registry", "deployment_registry", "agent_registry",
    ];

    /// <summary>The tables of its own that AbcDw keeps of who may sign in.</summary>
    private static readonly string[] AccessTables =
        ["user_account", "user_password", "user_session", "sign_in_method", "user_identity", "sign_in_rule", "user_token"];

    /// <summary>The tables of its own that AbcDw keeps of the agent: its settings, and the chats users have with it.</summary>
    private static readonly string[] AgentTables = ["settings_revision", "chat", "chat_message"];

    /// <summary>The tables of its own that AbcDw keeps in the registry of data sources.</summary>
    private static readonly string[] SourceTables =
    [
        "connection", "data_source", "data_source_database", "dataset", "dataset_column", "dataset_column_comment",
        "data_source_description", "dataset_description",
        "directory_connection", "data_source_directory", "file_dataset", "file_dataset_column", "dataset_file",
        "dataset_load", "dataset_rejected_file", "file_dataset_folder", "dataset_archived_file",
    ];

    /// <summary>The tables of its own that AbcDw keeps in the registry of transformations.</summary>
    private static readonly string[] TransformationTables =
    [
        "transformation", "transformation_change", "transformation_revision", "transformation_revision_column",
        "transformation_column", "transformation_dependency", "transformation_identity_column",
        "transformation_incremental_fragment",
        "transformation_index", "transformation_index_column",
        "transformation_constraint", "transformation_constraint_column", "transformation_constraint_target",
        "transformation_change_clearing",
        "refresh_run", "refresh_execution", "transformation_publication", "refresh_cancel_request",
        "refresh_run_type", "refresh_execution_load", "transformation_earlier_value",
        "refresh_schedule", "refresh_schedule_change", "refresh_schedule_occurrence",
        "transformation_tag", "transformation_tag_assignment", "transformation_change_tag",
    ];

    /// <summary>The tables of its own that AbcDw keeps in the registry of validations.</summary>
    private static readonly string[] ValidationTables =
        ["validation", "validation_change", "validation_result", "validation_check"];

    /// <summary>The tables of its own that AbcDw keeps in the registry of reference definitions.</summary>
    private static readonly string[] ReferenceTables =
        ["reference_change", "reference_change_column", "reference_change_description", "reference_check"];

    /// <summary>
    /// The tables a new database of a test lacks, as <c>schema.name</c>, in the order they are
    /// created: every table of AbcDw's own but those that keep users.
    /// </summary>
    private static readonly string[] Tables =
    [
        .. SourceTables.Select(table => $"data_source_registry.{table}"),
        .. TransformationTables.Select(table => $"transformation_registry.{table}"),
        .. ValidationTables.Select(table => $"validation_registry.{table}"),
        .. ReferenceTables.Select(table => $"reference_registry.{table}"),
        "semantic_registry.object",
        "semantic_registry.object_revision",
        "report_registry.report",
        "report_registry.report_revision",
        "deployment_registry.environment",
        "deployment_registry.secret",
        "deployment_registry.environment_variable",
        .. AgentTables.Select(table => $"agent_registry.{table}"),
    ];

    /// <summary>
    /// What setting a database up does after its schemas and tables, in a database that has
    /// given the roles nothing yet: the three roles, each with the one before it, and what
    /// each may do in the schemas of the warehouse.
    /// </summary>
    private static readonly string[] RoleSteps =
    [
        "Create role abcdw_consumer if it does not exist",
        "Create role abcdw_engineer if it does not exist",
        "Create role abcdw_administrator if it does not exist",
        "Give role abcdw_consumer to role abcdw_engineer",
        "Give role abcdw_engineer to role abcdw_administrator",
        "Give role abcdw_administrator to the login AbcDw connects with",
        "Let role abcdw_consumer read what schema transform holds",
        "Let role abcdw_consumer read what schema warehouse holds",
        "Let role abcdw_consumer read what schema reference holds",
        "Let role abcdw_consumer read what schema validation holds",
        "Let role abcdw_engineer change the rows of the tables in schema warehouse",
        "Let role abcdw_engineer own objects in schema transform",
        "Let role abcdw_engineer own objects in schema validation",
        "Create or replace routine transform.up_run_as_consumer, through which SQL is run as role abcdw_consumer",
        "Create or replace routine transform.up_run_as_engineer, through which SQL is run as role abcdw_engineer",
    ];

    private static readonly string[] Roles = ["abcdw_consumer", "abcdw_engineer", "abcdw_administrator"];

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
        // The schema that keeps users comes before the agent's, whose chats are those of users.
        Assert.Equal(
            [.. Schemas.SkipLast(1), "access_registry", "agent_registry"],
            schemas.Select(schema => schema!["name"]!.GetValue<string>()));
        Assert.Equal(
            [
                "Warehouse", "Warehouse", "Warehouse", "Warehouse", "Catalog", "Catalog", "Catalog", "Catalog", "Catalog", "Catalog",
                "Deployment", "Deployment", "Deployment",
            ],
            schemas.Select(schema => schema!["group"]!.GetValue<string>()));
        Assert.All(schemas, schema => Assert.False(string.IsNullOrWhiteSpace(schema!["holds"]!.GetValue<string>())));

        // The registries have tables of AbcDw's own. The other schemas hold what users define.
        Assert.Equal(SourceTables, Texts(schemas[4]!["tables"]));
        Assert.Equal(TransformationTables, Texts(schemas[5]!["tables"]));
        Assert.Equal(ValidationTables, Texts(schemas[6]!["tables"]));
        Assert.Equal(ReferenceTables, Texts(schemas[7]!["tables"]));
        Assert.Equal(["object", "object_revision"], Texts(schemas[8]!["tables"]));
        Assert.Equal(["report", "report_revision"], Texts(schemas[9]!["tables"]));
        Assert.Equal(["environment", "secret", "environment_variable"], Texts(schemas[10]!["tables"]));
        Assert.Equal(AccessTables, Texts(schemas[11]!["tables"]));
        Assert.Equal(AgentTables, Texts(schemas[12]!["tables"]));
        Assert.All(schemas.Take(4), schema => Assert.Empty(schema!["tables"]!.AsArray()));
    }

    [Fact]
    public async Task NoAnswerShowsThePassword()
    {
        Assert.Contains(ApiFixture.Password, Api.ConnectionString);

        foreach (var path in new[] { "/api/administration/database", "/api/administration/database/state" })
        {
            var body = await (await Client.GetAsync(path)).Content.ReadAsStringAsync();

            Assert.DoesNotContain(ApiFixture.Password, body);

            // Nor is anything in them called a password. The table that keeps the hashes of users' passwords is named.
            Assert.DoesNotContain("\"password\"", body, StringComparison.OrdinalIgnoreCase);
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

        // The tests are signed in as the login the server was made with, which is a superuser.
        Assert.False(string.IsNullOrWhiteSpace(before["login"]!.GetValue<string>()));
        Assert.True(before["loginIsSuperuser"]!.GetValue<bool>());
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
        await own.Sql.ExecuteAsync(new CreateSchemaCommand("validation_registry"));
        string[] missing =
        [
            "transform", "reference", "validation", "data_source_registry", "transformation_registry", "reference_registry",
            "semantic_registry", "report_registry", "deployment_registry", "agent_registry",
        ];

        var preview = await PostAsync(own.Client, "/api/administration/database/setup?preview=true");

        Assert.True(preview["wouldSucceed"]!.GetValue<bool>());
        Assert.Null(preview["failureReason"]);
        Assert.Empty(preview["warnings"]!.AsArray());
        var descriptions = Descriptions(preview);
        Assert.Equal(
            missing.Select(schema => $"Create schema {schema} if it does not exist"), descriptions.Take(missing.Length));
        Assert.Equal(Tables.Length + RoleSteps.Length, descriptions.Length - missing.Length);
        Assert.All(
            Tables.Zip(descriptions.Skip(missing.Length)),
            pair => Assert.StartsWith($"Create table {pair.First} with columns ", pair.Second));

        // And last the roles, with what each is given.
        Assert.Equal(RoleSteps, descriptions.Skip(missing.Length + Tables.Length));
        Assert.All(preview["steps"]!.AsArray(), step => Assert.NotEmpty(step!["statements"]!.AsArray()));

        var state = await GetAsync(own.Client, "/api/administration/database/state");
        Assert.Equal(missing, Texts(state["missingSchemas"]));
        Assert.Equal(Tables.Length, MissingTables(state).Length);
        Assert.Equal(Roles, Texts(state["missingRoles"]));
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
        Assert.All(Descriptions(preview).Take(Tables.Length), description => Assert.StartsWith("Create table ", description));

        // No schema is made again. The roles had been given nothing here, so they follow the tables.
        Assert.Equal(RoleSteps, Descriptions(preview).Skip(Tables.Length));

        var after = await PostAsync(own.Client, "/api/administration/database/setup");
        Assert.Empty(Texts(after["missingSchemas"]));
        Assert.Empty(MissingTables(after));
        Assert.Empty(Texts(after["missingRoles"]));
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
        Assert.Empty(again["outdatedProcedures"]!.AsArray());
    }

    [Fact]
    public async Task TheStateSaysWhetherAStatementHasOneViewOfTheDataAndTurningThatOnIsAskedForOnItsOwn()
    {
        await using var own = await StartApiOverNewDatabaseAsync();
        await PostAsync(own.Client, "/api/administration/database/setup");

        // PostgreSQL gives a statement one view of the data always, so there is nothing to turn on here:
        // what a database that has it as a setting does is tried against that engine.
        var state = await GetAsync(own.Client, "/api/administration/database/state");
        Assert.True(state["snapshotReads"]!.GetValue<bool>());

        var preview = await PostAsync(own.Client, "/api/administration/database/snapshot-reads/enable?preview=true");
        Assert.True(preview["wouldSucceed"]!.GetValue<bool>());
        Assert.Empty(preview["steps"]!.AsArray().SelectMany(step => step!["statements"]!.AsArray()));

        var after = await PostAsync(own.Client, "/api/administration/database/snapshot-reads/enable");
        Assert.True(after["snapshotReads"]!.GetValue<bool>());
        Assert.True(after["answers"]!.GetValue<bool>());
    }

    [Fact]
    public async Task AProcedureThatIsNotTheOneAbcDwGeneratesIsToldAndSettingUpMakesItAgain()
    {
        await using var own = await StartApiOverNewDatabaseAsync();
        await PostAsync(own.Client, "/api/administration/database/setup");
        var registered = await own.Client.PostAsJsonAsync("/api/transformations", new
        {
            id = "sales",
            sql = "SELECT CAST(1 AS bigint) AS id",
            columns = new[] { new { name = "id", dataKind = "Int64", isNullable = false } },
            mergeKeyColumns = new[] { "id" },
        });
        Assert.Equal(HttpStatusCode.Created, registered.StatusCode);

        // As a version of AbcDw that wrote a load differently would have left it.
        var load = DataTransformationInternalDefinition.LoadProcedureOf("sales");
        await own.Sql.ExecuteAsync(new CreateOrReplaceProcedureCommand(new SqlProcedure
        {
            Name = load,
            Definition = "DELETE FROM warehouse.sales;",
            RunsAs = AbcDwRoles.Engineer,
        }));

        var before = await GetAsync(own.Client, "/api/administration/database/state");
        var preview = await PostAsync(own.Client, "/api/administration/database/setup?preview=true");
        var after = await PostAsync(own.Client, "/api/administration/database/setup");

        // The database lacks nothing, and says which procedure is behind.
        Assert.Empty(Texts(before["missingSchemas"]));
        Assert.Empty(MissingTables(before));
        Assert.Empty(Texts(before["missingRoles"]));
        Assert.Equal(
            """[{"schema":"transform","name":"up_load_sales"}]""", before["outdatedProcedures"]!.ToJsonString());

        // Setting up makes that one again, and nothing else.
        Assert.True(preview["wouldSucceed"]!.GetValue<bool>());
        Assert.Equal(2, Descriptions(preview).Length);
        Assert.Equal("Create or replace procedure transform.up_load_sales", Descriptions(preview)[^1]);
        Assert.Empty(after["outdatedProcedures"]!.AsArray());
        Assert.Empty((await PostAsync(own.Client, "/api/administration/database/setup?preview=true"))["steps"]!.AsArray());
        Assert.Empty((await new DataTransformationController(own.Sql).GetProblemsAsync("sales")));
    }

    [Fact]
    public async Task ADatabaseThatDoesNotAnswerLetsNobodyInAndSaysNoMoreThanThatItDoesNot()
    {
        await using var own = await Api.StartApiAsync(ApiFixture.UnreachableConnectionString, signedIn: false);

        // Whether someone is signed in is for the database to say, so nobody is let in, whatever they hold.
        var holdingASession = own.Anonymous();
        holdingASession.DefaultRequestHeaders.Add("Cookie", $"{TestApi.SessionCookie}=a-session-from-before");
        var answers = new[]
        {
            await holdingASession.GetAsync("/api/administration/database"),
            await holdingASession.GetAsync("/api/administration/database/state"),
            await holdingASession.GetAsync("/api/administration/database/connection-kinds"),
            await holdingASession.PostAsync("/api/administration/database/setup", null),
            await holdingASession.GetAsync("/api/session"),
            await own.Client.GetAsync("/api/session"),
            await own.Client.GetAsync("/api/health"),
        };

        // Where the settings point, and why the database did not answer, are for the host's log.
        foreach (var answer in answers)
        {
            var body = await answer.Content.ReadAsStringAsync();
            Assert.True(answer.StatusCode == HttpStatusCode.ServiceUnavailable, $"{answer.RequestMessage!.RequestUri}: {answer.StatusCode} {body}");
            Assert.Contains("did not answer", body);
            Assert.DoesNotContain("127.0.0.1", body);
            Assert.DoesNotContain("nobody", body.Replace("so nobody can be signed in", ""));
            Assert.DoesNotContain("nowhere", body);
        }

        Assert.Contains(own.Log.Messages, message => message.Contains("the database did not answer"));

        // Someone who holds no session is told to sign in, which asks the database nothing.
        await AssertProblemAsync(await own.Client.GetAsync("/api/administration/database"), HttpStatusCode.Unauthorized);
    }

    // Whether the database holds shapes

    [Fact]
    public async Task TheDatabaseSaysWhetherItHoldsShapesAndEnablingThemInstallsWhatIsMissing()
    {
        await using var own = await StartApiOverNewDatabaseAsync();

        var before = await GetAsync(own.Client, "/api/administration/database/shapes");
        Assert.Equal("CanBeEnabled", before["availability"]!.GetValue<string>());
        Assert.Equal("The extension PostGIS is not installed in this database.", before["reason"]!.GetValue<string>());

        var preview = await PostAsync(own.Client, "/api/administration/database/shapes/enable?preview=true");
        Assert.True(preview["wouldSucceed"]!.GetValue<bool>());
        Assert.Equal(["Install what columns of shapes need"], Descriptions(preview));
        Assert.Equal(["CREATE EXTENSION IF NOT EXISTS postgis"], Texts(preview["steps"]![0]!["statements"]));
        Assert.Equal(
            "CanBeEnabled", (await GetAsync(own.Client, "/api/administration/database/shapes"))["availability"]!.GetValue<string>());

        var enabled = await PostAsync(own.Client, "/api/administration/database/shapes/enable");
        Assert.Equal("Available", enabled["availability"]!.GetValue<string>());
        Assert.Null(enabled["reason"]);
        Assert.Equal(enabled.ToJsonString(), (await GetAsync(own.Client, "/api/administration/database/shapes")).ToJsonString());

        // The database every test shares was given PostGIS when it was made.
        Assert.Equal("Available", (await GetAsync("/api/administration/database/shapes"))["availability"]!.GetValue<string>());
    }

    // What the database can connect to

    [Fact]
    public async Task ConnectionKindsSayWhetherTheyCanBeMadeAndEnablingInstallsWhatIsMissing()
    {
        await using var own = await StartApiOverNewDatabaseAsync();

        var before = (await GetAsync(own.Client, "/api/administration/database/connection-kinds")).AsArray();
        Assert.Equal(["Postgres", "SqlServer"], before.Select(each => each!["kind"]!.GetValue<string>()));
        var kind = before[0]!;
        Assert.Equal("""["Prefer","Require","VerifyFull"]""", kind["encryptions"]!.ToJsonString());
        Assert.Null(kind["encryptionNote"]);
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

        // A SQL Server is reached through an extension of its own, encrypted as FreeTDS is set up. The
        // constraints and indexes of its tables are read through the same extension, and need nothing more.
        var sqlServer = before[1]!;
        Assert.Equal("CanBeEnabled", sqlServer["availability"]!.GetValue<string>());
        Assert.Equal("The extension tds_fdw is not installed in this database.", sqlServer["reason"]!.GetValue<string>());
        Assert.Equal("CanBeEnabled", sqlServer["definitions"]!.GetValue<string>());
        Assert.Equal(
            "The extension tds_fdw is not installed in this database.", sqlServer["definitionsReason"]!.GetValue<string>());
        Assert.Equal("""["Require"]""", sqlServer["encryptions"]!.ToJsonString());
        Assert.NotNull(sqlServer["encryptionNote"]);
        var sqlServerPreview = await PostAsync(
            own.Client, "/api/administration/database/connection-kinds/SqlServer/enable?preview=true");
        Assert.Equal(["Install what a link to a SQL Server needs"], Descriptions(sqlServerPreview));
        Assert.Equal(["CREATE EXTENSION IF NOT EXISTS tds_fdw"], Texts(sqlServerPreview["steps"]![0]!["statements"]));
    }

    [Fact]
    public async Task AKindOfConnectionThatIsNotOneOfTheKindsCannotBeEnabled()
    {
        await AssertProblemAsync(
            await Client.PostAsync("/api/administration/database/connection-kinds/Oracle/enable", null),
            HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task AnAddressUnderAdministrationThatIsNotAnEndpointIsNotFound()
    {
        await AssertProblemAsync(await Client.GetAsync("/api/administration/databases/catalog"), HttpStatusCode.NotFound);
        await AssertProblemAsync(
            await Client.PostAsync("/api/administration/database/schemas", null), HttpStatusCode.NotFound);
    }
}
