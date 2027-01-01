using Xunit;

namespace AbcDw.Engine.ContractTests;

/// <summary>
/// What can be asked of the database as a whole. Each test describes a database that is to
/// hold schemas of its own, so the tests can share the one database of the fixture.
/// </summary>
public abstract class DatabaseContractTests(SqlEngineFixture engine) : SqlContractTests(engine)
{
    /// <summary>The fixture's database, described as one that is to hold the schemas given.</summary>
    private AbcDwDatabase Database(params string[] schemas) => DatabaseOf(Controller, schemas);

    private static AbcDwDatabase DatabaseOf(ISqlDbController controller, params string[] schemas) =>
        DatabaseOf(controller, schemas, []);

    private static AbcDwDatabase DatabaseOf(ISqlDbController controller, string[] schemas, SqlTable[] tables) => new(
        controller,
        schemas.Select(schema => new AbcDwSchema(schema, AbcDwSchemaGroup.Warehouse, $"What {schema} holds.")).ToArray(),
        tables);

    /// <summary>A table of customers, and a table of orders whose foreign key refers to it.</summary>
    private static SqlTable[] CustomersAndOrders(string schema) =>
    [
        new SqlTable
        {
            Name = new(schema, "customers"),
            Columns = [new SqlColumn { Name = new("customer_id"), DataKind = SqlDataKind.Int64, IsNullable = false }],
            KeyColumns = [new("customer_id")],
        },
        new SqlTable
        {
            Name = new(schema, "orders"),
            Columns =
            [
                new SqlColumn { Name = new("order_id"), DataKind = SqlDataKind.Int64, IsNullable = false },
                new SqlColumn { Name = new("customer_id"), DataKind = SqlDataKind.Int64, IsNullable = false },
            ],
            KeyColumns = [new("order_id")],
            ForeignKeys =
            [
                new SqlForeignKey
                {
                    Name = "fk_orders_customers",
                    Columns = [new("customer_id")],
                    ReferencedTable = new(schema, "customers"),
                    ReferencedColumns = [new("customer_id")],
                },
            ],
        },
    ];

    private static string[] Names(IEnumerable<SqlTable> tables) => tables.Select(table => table.Name.Name).ToArray();

    private static string[] Names(IEnumerable<AbcDwSchema> schemas) => schemas.Select(schema => schema.Name).ToArray();

    [Fact]
    public async Task StateSaysTheVersionAndWhichSchemasAreMissing()
    {
        var existing = Unique("existing");
        var missing = Unique("missing");
        var alsoMissing = Unique("also_missing");
        await Controller.ExecuteAsync(new CreateSchemaCommand(existing));

        var state = await Database(missing, existing, alsoMissing).GetStateAsync();

        Assert.True(state.Answers);
        Assert.Null(state.Error);
        Assert.Equal(await Controller.QueryAsync(new GetServerVersionQuery()), state.Version);
        Assert.Equal([missing, alsoMissing], Names(state.MissingSchemas));
    }

    [Fact]
    public async Task SetUpCreatesTheMissingSchemasAndLeavesTheOthersAsTheyAre()
    {
        var existing = Unique("existing");
        var missing = Unique("missing");
        var table = new SqlObjectName(existing, "orders");
        await Controller.ExecuteAsync(new CreateSchemaCommand(existing));
        await Controller.ExecuteAsync(new CreateTableCommand(OrdersTable(table)));
        var database = Database(existing, missing);

        await database.SetUpAsync();

        Assert.Empty((await database.GetStateAsync()).MissingSchemas);
        Assert.True(await Controller.QueryAsync(new SchemaExistsQuery(missing)));
        Assert.True(await Controller.QueryAsync(new ObjectExistsQuery(table, SqlObjectKind.Table)));
    }

    [Fact]
    public async Task PlanCreatesOnlyTheMissingSchemasAndChangesNothing()
    {
        var existing = Unique("existing");
        var missing = Unique("missing");
        await Controller.ExecuteAsync(new CreateSchemaCommand(existing));
        var database = Database(existing, missing);

        var plan = await database.PlanSetUpAsync();
        var preview = await Controller.QueryAsync(new PreviewBatchQuery(plan.Commands));

        Assert.Equal([new CreateSchemaCommand(missing)], plan.Commands);
        Assert.True(preview.WouldSucceed);
        Assert.Equal([$"Create schema {missing} if it does not exist"], preview.Steps.Select(step => step.Description));
        Assert.False(await Controller.QueryAsync(new SchemaExistsQuery(missing)));
    }

    [Fact]
    public async Task PlanIsEmptyOnceNothingIsMissingAndSettingUpAgainIsHarmless()
    {
        var database = Database(Unique("one"), Unique("two"));
        await database.SetUpAsync();

        var plan = await database.PlanSetUpAsync();
        var preview = await Controller.QueryAsync(new PreviewBatchQuery(plan.Commands));
        await database.SetUpAsync();

        Assert.Empty(plan.Commands);
        Assert.True(preview.WouldSucceed);
        Assert.Empty(preview.Steps);
        Assert.Empty((await database.GetStateAsync()).MissingSchemas);
    }

    [Fact]
    public async Task TablesAreMissingUntilSetUpCreatesThemAfterTheirSchema()
    {
        var schema = Unique("registry");
        var database = DatabaseOf(Controller, [schema], CustomersAndOrders(schema));

        var before = await database.GetStateAsync();
        var plan = await database.PlanSetUpAsync();
        var preview = await Controller.QueryAsync(new PreviewBatchQuery(plan.Commands));

        Assert.Equal([schema], Names(before.MissingSchemas));
        Assert.Equal(["customers", "orders"], Names(before.MissingTables));
        Assert.False(before.IsSetUp);
        Assert.True(preview.WouldSucceed, preview.Failure?.Reason);
        Assert.Equal(
            [$"Create schema {schema} if it does not exist", $"Create table {schema}.customers", $"Create table {schema}.orders"],
            preview.Steps.Select(step => step.Description.Split(" with ")[0]));
        Assert.False(await Controller.QueryAsync(new SchemaExistsQuery(schema)));

        await database.SetUpAsync();

        var after = await database.GetStateAsync();
        Assert.True(after.IsSetUp);
        Assert.Empty(after.MissingTables);
        var orders = await Controller.QueryAsync(new GetTableQuery(new(schema, "orders")));
        Assert.Equal(["order_id"], orders!.KeyColumns.Select(key => key.Name));
        Assert.Equal(["fk_orders_customers"], orders.ForeignKeys.Select(key => key.Name));
    }

    [Fact]
    public async Task SetUpCreatesOnlyTheTablesThatAreMissing()
    {
        var schema = Unique("registry");
        var tables = CustomersAndOrders(schema);
        await Controller.ExecuteAsync(new CreateSchemaCommand(schema));
        await Controller.ExecuteAsync(new CreateTableCommand(tables[0]));
        await Engine.InsertRowsAsync(tables[0].Name, ["customer_id"], [7L]);
        var database = DatabaseOf(Controller, [schema], tables);

        var state = await database.GetStateAsync();
        var plan = await database.PlanSetUpAsync();
        await database.SetUpAsync();

        Assert.Empty(state.MissingSchemas);
        Assert.Equal(["orders"], Names(state.MissingTables));
        Assert.Equal([new CreateTableCommand(tables[1])], plan.Commands);
        Assert.True((await database.GetStateAsync()).IsSetUp);

        // The table that was there keeps its rows.
        Assert.Equal([[7L]], await RowsAsync(tables[0].Name, "customer_id"));
    }

    [Fact]
    public async Task AnEmptyDatabaseLacksEverythingOfAbcDwsAndHasItAllOnceSetUp()
    {
        var empty = await Engine.CreateEmptyDatabaseAsync();
        await using var disposal = empty as IAsyncDisposable;
        var database = new AbcDwDatabase(empty);

        var before = await database.GetStateAsync();
        await database.SetUpAsync();
        var after = await database.GetStateAsync();

        Assert.True(before.Answers);
        Assert.Equal(
            [
                "transform", "warehouse", "reference", "validation", "data_source_registry", "transformation_registry",
                "validation_registry", "reference_registry", "semantic_registry", "report_registry", "deployment_registry",
                "access_registry", "agent_registry",
            ],
            Names(before.MissingSchemas));
        Assert.Equal(
            [
                "connection", "data_source", "data_source_database", "dataset", "dataset_column", "dataset_column_comment",
                "data_source_description", "dataset_description",
                "directory_connection", "data_source_directory", "file_dataset", "file_dataset_column", "dataset_file",
                "dataset_load", "dataset_rejected_file", "file_dataset_folder", "dataset_archived_file",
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
                "validation", "validation_change", "validation_result", "validation_check",
                "reference_change", "reference_change_column", "reference_change_description", "reference_check",
                "object", "object_revision", "report", "report_revision",
                "environment", "secret", "environment_variable",
                "user_account", "user_password", "user_session", "sign_in_method", "user_identity", "sign_in_rule", "user_token",
                "settings_revision", "chat", "chat_message",
            ],
            Names(before.MissingTables));
        Assert.True(after.IsSetUp);
        Assert.Empty((await database.PlanSetUpAsync()).Commands);

        var columns = await empty.QueryAsync(new GetTableQuery(new("data_source_registry", "dataset_column")));
        Assert.Equal(["source_id", "dataset_id", "name"], columns!.KeyColumns.Select(key => key.Name));
        Assert.Equal(["fk_dataset_column_dataset"], columns.ForeignKeys.Select(key => key.Name));

        // A comment is kept for a column the dataset has, revision by revision.
        var comments = await empty.QueryAsync(new GetTableQuery(new("data_source_registry", "dataset_column_comment")));
        Assert.Equal(["source_id", "dataset_id", "column_name", "revision"], comments!.KeyColumns.Select(key => key.Name));
        var toColumn = Assert.Single(comments.ForeignKeys);
        Assert.Equal("fk_dataset_column_comment_dataset_column", toColumn.Name);
        Assert.Equal("dataset_column", toColumn.ReferencedTable.Name);
        Assert.Equal(["source_id", "dataset_id", "name"], toColumn.ReferencedColumns.Select(column => column.Name));

        // A reference's description is kept for an entry of its definition.
        var descriptions = await empty.QueryAsync(
            new GetTableQuery(new("reference_registry", "reference_change_description")));
        Assert.Equal(["reference_id", "sequence"], descriptions!.KeyColumns.Select(key => key.Name));
        var toEntry = Assert.Single(descriptions.ForeignKeys);
        Assert.Equal("fk_reference_change_description_reference_change", toEntry.Name);
        Assert.Equal("reference_change", toEntry.ReferencedTable.Name);
        Assert.Equal(["reference_id", "sequence"], toEntry.ReferencedColumns.Select(column => column.Name));
    }

    // SQL that users write runs as the login AbcDw is signed in as, so whether the server holds
    // that login to any rule is part of what is known of the database.
    [Fact]
    public async Task TheStateSaysWhichLoginIsSignedInAndWhetherTheServerHoldsItToNoRule()
    {
        // The tests are signed in as the login the server was made with, which is a superuser.
        var state = await Database().GetStateAsync();

        Assert.NotNull(state.Login);
        Assert.True(state.Login.IsSuperuser);
        Assert.False(string.IsNullOrWhiteSpace(state.Login.Name));
        Assert.Equal(state.Login, await Controller.QueryAsync(new GetLoginQuery()));

        var limited = await Engine.CreateControllerOfLimitedLoginAsync();
        await using var disposal = limited as IAsyncDisposable;
        var login = await limited.QueryAsync(new GetLoginQuery());

        Assert.False(login.IsSuperuser);
        Assert.NotEqual(state.Login.Name, login.Name);
        Assert.Equal(login, (await DatabaseOf(limited).GetStateAsync()).Login);
    }

    [Fact]
    public async Task ADatabaseThatDoesNotAnswerIsAStateNotAnError()
    {
        var unreachable = Engine.CreateUnreachableController();
        await using var disposal = unreachable as IAsyncDisposable;
        var database = DatabaseOf(unreachable, Unique("unknown"));

        var state = await database.GetStateAsync();

        Assert.False(state.Answers);
        Assert.False(string.IsNullOrWhiteSpace(state.Error));
        Assert.Null(state.Version);
        Assert.Null(state.Login);
        Assert.Empty(state.MissingSchemas);
        Assert.Empty(state.MissingTables);
        Assert.False(state.IsSetUp);

        // What cannot be looked at cannot be planned: the engine's own error is passed on.
        await Assert.ThrowsAnyAsync<Exception>(() => database.PlanSetUpAsync());
        await Assert.ThrowsAnyAsync<Exception>(() => database.SetUpAsync());
    }
}
