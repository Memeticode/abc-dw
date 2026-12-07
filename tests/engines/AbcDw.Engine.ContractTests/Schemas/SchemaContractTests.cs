using Xunit;

namespace AbcDw.Engine.ContractTests;

public abstract class SchemaContractTests(SqlEngineFixture engine) : SqlContractTests(engine)
{
    [Fact]
    public async Task CreatedSchemaExistsAndCanHoldATable()
    {
        var schema = Unique("sales");
        Assert.False(await Controller.QueryAsync(new SchemaExistsQuery(schema)));

        await Controller.ExecuteAsync(new CreateSchemaCommand(schema));

        Assert.True(await Controller.QueryAsync(new SchemaExistsQuery(schema)));

        var table = new SqlObjectName(schema, "orders");
        await Controller.ExecuteAsync(new CreateTableCommand(OrdersTable(table)));
        Assert.True(await Controller.QueryAsync(new ObjectExistsQuery(table, SqlObjectKind.Table)));
    }

    [Fact]
    public async Task CreatingAnExistingSchemaKeepsItsContents()
    {
        var schema = Unique("sales");
        var table = new SqlObjectName(schema, "orders");
        await Controller.ExecuteAsync(new CreateSchemaCommand(schema));
        await Controller.ExecuteAsync(new CreateTableCommand(OrdersTable(table)));

        await Controller.ExecuteAsync(new CreateSchemaCommand(schema));

        Assert.True(await Controller.QueryAsync(new ObjectExistsQuery(table, SqlObjectKind.Table)));
    }

    [Fact]
    public async Task DroppingASchemaThatHoldsNothingRemovesIt()
    {
        var schema = Unique("sales");
        await Controller.ExecuteAsync(new CreateSchemaCommand(schema));

        await Controller.ExecuteAsync(new DropSchemaCommand(schema));

        Assert.False(await Controller.QueryAsync(new SchemaExistsQuery(schema)));
    }

    [Fact]
    public async Task DroppingASchemaThatDoesNotExistDoesNothing()
    {
        await Controller.ExecuteAsync(new DropSchemaCommand(Unique("missing")));
    }

    [Fact]
    public async Task DroppingASchemaThatStillHoldsATableIsRefusedAndKeepsBoth()
    {
        var schema = Unique("sales");
        var table = new SqlObjectName(schema, "orders");
        await Controller.ExecuteAsync(new CreateSchemaCommand(schema));
        await Controller.ExecuteAsync(new CreateTableCommand(OrdersTable(table)));

        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Controller.ExecuteAsync(new DropSchemaCommand(schema)));

        Assert.Equal($"Schema {schema} cannot be dropped because it still holds something.", refusal.Message);
        Assert.True(await Controller.QueryAsync(new SchemaExistsQuery(schema)));
        Assert.True(await Controller.QueryAsync(new ObjectExistsQuery(table, SqlObjectKind.Table)));
    }

    [Fact]
    public async Task ASchemaIsDroppedOnceWhatItHeldIsDroppedInTheSameBatch()
    {
        var schema = Unique("sales");
        var table = new SqlObjectName(schema, "orders");
        await Controller.ExecuteAsync(new CreateSchemaCommand(schema));
        await Controller.ExecuteAsync(new CreateTableCommand(OrdersTable(table)));
        ISqlCommand[] commands = [new DropObjectCommand(table, SqlObjectKind.Table), new DropSchemaCommand(schema)];

        var preview = await Controller.QueryAsync(new PreviewBatchQuery(commands));
        Assert.True(preview.WouldSucceed);
        Assert.Equal($"Drop schema {schema} if it exists", preview.Steps[1].Description);
        Assert.True(await Controller.QueryAsync(new SchemaExistsQuery(schema)));

        await Controller.ExecuteAsync(new BatchCommand(commands));

        Assert.False(await Controller.QueryAsync(new SchemaExistsQuery(schema)));
    }

    [Fact]
    public async Task ABatchThatDropsASchemaStillHoldingSomethingIsUndone()
    {
        var schema = Unique("sales");
        var kept = new SqlObjectName(schema, "kept");
        var dropped = new SqlObjectName(schema, "dropped");
        await Controller.ExecuteAsync(new CreateSchemaCommand(schema));
        await Controller.ExecuteAsync(new CreateTableCommand(OrdersTable(kept)));
        await Controller.ExecuteAsync(new CreateTableCommand(OrdersTable(dropped)));

        var failure = await Assert.ThrowsAsync<SqlBatchException>(() => Controller.ExecuteAsync(new BatchCommand(
            [new DropObjectCommand(dropped, SqlObjectKind.Table), new DropSchemaCommand(schema)])));

        Assert.Equal($"Schema {schema} cannot be dropped because it still holds something.", failure.Failure.Reason);
        Assert.True(await Controller.QueryAsync(new ObjectExistsQuery(dropped, SqlObjectKind.Table)));
        Assert.True(await Controller.QueryAsync(new ObjectExistsQuery(kept, SqlObjectKind.Table)));
    }
}
