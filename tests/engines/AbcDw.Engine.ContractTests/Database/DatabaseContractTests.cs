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

    private static AbcDwDatabase DatabaseOf(ISqlDbController controller, params string[] schemas) => new(
        controller,
        schemas.Select(schema => new AbcDwSchema(schema, AbcDwSchemaGroup.Warehouse, $"What {schema} holds.")).ToArray());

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
    public async Task ADatabaseThatDoesNotAnswerIsAStateNotAnError()
    {
        var unreachable = Engine.CreateUnreachableController();
        await using var disposal = unreachable as IAsyncDisposable;
        var database = DatabaseOf(unreachable, Unique("unknown"));

        var state = await database.GetStateAsync();

        Assert.False(state.Answers);
        Assert.False(string.IsNullOrWhiteSpace(state.Error));
        Assert.Null(state.Version);
        Assert.Empty(state.MissingSchemas);

        // What cannot be looked at cannot be planned: the engine's own error is passed on.
        await Assert.ThrowsAnyAsync<Exception>(() => database.PlanSetUpAsync());
        await Assert.ThrowsAnyAsync<Exception>(() => database.SetUpAsync());
    }
}
