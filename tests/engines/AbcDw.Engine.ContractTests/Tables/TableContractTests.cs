using Xunit;

namespace AbcDw.Engine.ContractTests;

public abstract class TableContractTests(SqlEngineFixture engine) : SqlContractTests(engine)
{
    [Fact]
    public async Task CreatedTableExistsAndReadsBackWithItsColumnsAndKey()
    {
        var name = new SqlObjectName("warehouse", Unique("orders"));
        Assert.False(await Controller.QueryAsync(new ObjectExistsQuery(name, SqlObjectKind.Table)));

        await Controller.ExecuteAsync(new CreateTableCommand(OrdersTable(name)));

        Assert.True(await Controller.QueryAsync(new ObjectExistsQuery(name, SqlObjectKind.Table)));

        var table = await Controller.QueryAsync(new GetTableQuery(name));
        Assert.NotNull(table);
        Assert.Equal(name, table.Name);
        Assert.Equal(new[] { "order_id", "customer", "amount", "ordered_on" }, ColumnNames(table.Columns));
        Assert.Equal(
            new[] { SqlDataKind.Int64, SqlDataKind.String, SqlDataKind.Decimal, SqlDataKind.Date },
            DataKinds(table.Columns));
        Assert.False(table.Columns[0].IsNullable);
        Assert.True(table.Columns[1].IsNullable);
        Assert.Equal(new[] { new SqlColumnName("order_id") }, table.KeyColumns);
    }

    [Fact]
    public async Task TablesOfASchemaAreListedInNameOrderWithoutItsViews()
    {
        var second = new SqlObjectName("warehouse", Unique("listed_b"));
        var first = new SqlObjectName("warehouse", Unique("listed_a"));
        var elsewhere = new SqlObjectName("transform", Unique("listed_c"));
        var view = new SqlObjectName("warehouse", Unique("listed_v"));
        await Controller.ExecuteAsync(new CreateTableCommand(OrdersTable(second)));
        await Controller.ExecuteAsync(new CreateTableCommand(OrdersTable(first)));
        await Controller.ExecuteAsync(new CreateTableCommand(OrdersTable(elsewhere)));
        await Controller.ExecuteAsync(new CreateOrReplaceViewCommand(
            new SqlView { Name = view, Definition = $"SELECT order_id FROM {first.Schema}.{first.Name}" }));

        var tables = await Controller.QueryAsync(new GetTablesQuery("warehouse"));

        Assert.Contains(first, tables);
        Assert.Contains(second, tables);
        Assert.DoesNotContain(elsewhere, tables);
        Assert.DoesNotContain(view, tables);
        Assert.Equal(tables.OrderBy(table => table.Name, StringComparer.Ordinal), tables);
        Assert.Empty(await Controller.QueryAsync(new GetTablesQuery(Unique("no_schema"))));
    }

    [Fact]
    public async Task TableCanBeKeyedOnTextAndOtherColumnsTogether()
    {
        var name = new SqlObjectName("warehouse", Unique("order_lines"));
        await Controller.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = name,
            Columns =
            [
                new SqlColumn { Name = new("order_code"), DataKind = SqlDataKind.String },
                new SqlColumn { Name = new("line_number"), DataKind = SqlDataKind.Int32 },
                new SqlColumn { Name = new("note"), DataKind = SqlDataKind.String },
            ],
            KeyColumns = [new("order_code"), new("line_number")],
        }));
        await Engine.InsertRowsAsync(
            name,
            ["order_code", "line_number", "note"],
            ["B-2", 1, null],
            ["A-1", 2, "second"],
            ["A-1", 1, "first"]);

        var table = await Controller.QueryAsync(new GetTableQuery(name));
        Assert.NotNull(table);
        Assert.Equal(new[] { new SqlColumnName("order_code"), new SqlColumnName("line_number") }, table.KeyColumns);
        Assert.Equal(
            new[] { SqlDataKind.String, SqlDataKind.Int32, SqlDataKind.String },
            DataKinds(table.Columns));

        // Rows come back in key order, and key columns never allow null.
        Assert.Equal(
            new object?[][]
            {
                new object?[] { "A-1", 1 },
                new object?[] { "A-1", 2 },
                new object?[] { "B-2", 1 },
            },
            await RowsAsync(name, "order_code", "line_number"));
        Assert.False(table.Columns[0].IsNullable);
        Assert.False(table.Columns[1].IsNullable);
        Assert.True(table.Columns[2].IsNullable);
    }

    [Fact]
    public async Task ADatabaseThatHoldsShapesSaysSoAndEnablingThemAgainChangesNothing()
    {
        var holds = new SqlShapeSupport(SqlLinkAvailability.Available, null);

        Assert.Equal(holds, await Controller.QueryAsync(new GetShapeSupportQuery()));
        await Controller.ExecuteAsync(new EnableShapesCommand());

        Assert.Equal(holds, await Controller.QueryAsync(new GetShapeSupportQuery()));
        Assert.Contains(SqlDataKind.Geography, Kinds);
    }

    [Fact]
    public async Task EveryDataKindReadsBackAsTheSameKind()
    {
        var kinds = Kinds;
        var name = new SqlObjectName("warehouse", Unique("all_kinds"));

        await Controller.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = name,
            Columns = kinds.Select(kind => new SqlColumn { Name = new($"c_{kind}"), DataKind = kind }).ToArray(),
        }));

        var table = await Controller.QueryAsync(new GetTableQuery(name));
        Assert.NotNull(table);
        Assert.Equal(kinds, DataKinds(table.Columns));
    }

    [Fact]
    public async Task ColumnTypeWithNoDataKindIsRejected()
    {
        var name = new SqlObjectName("warehouse", Unique("shapes"));
        await Engine.CreateTableWithUnsupportedColumnAsync(name);

        await Assert.ThrowsAsync<NotSupportedException>(() => Controller.QueryAsync(new GetTableQuery(name)));
    }

    [Fact]
    public async Task MissingTableReadsBackAsNull()
    {
        var name = new SqlObjectName("warehouse", Unique("missing"));

        Assert.Null(await Controller.QueryAsync(new GetTableQuery(name)));
    }

    [Fact]
    public async Task ExistenceCheckDistinguishesObjectKinds()
    {
        var name = new SqlObjectName("warehouse", Unique("orders"));
        await Controller.ExecuteAsync(new CreateTableCommand(OrdersTable(name)));

        Assert.False(await Controller.QueryAsync(new ObjectExistsQuery(name, SqlObjectKind.View)));
    }

    [Fact]
    public async Task DroppedTableNoLongerExistsAndDroppingAgainDoesNothing()
    {
        var name = new SqlObjectName("warehouse", Unique("orders"));
        await Controller.ExecuteAsync(new CreateTableCommand(OrdersTable(name)));

        await Controller.ExecuteAsync(new DropObjectCommand(name, SqlObjectKind.Table));
        await Controller.ExecuteAsync(new DropObjectCommand(name, SqlObjectKind.Table));

        Assert.False(await Controller.QueryAsync(new ObjectExistsQuery(name, SqlObjectKind.Table)));
    }

    [Fact]
    public async Task UnsafeNamesAreRejectedBeforeReachingTheDatabase()
    {
        var name = new SqlObjectName("warehouse", "orders\"; DROP SCHEMA warehouse CASCADE; --");

        await Assert.ThrowsAsync<ArgumentException>(
            () => Controller.ExecuteAsync(new DropObjectCommand(name, SqlObjectKind.Table)));
        Assert.True(await Controller.QueryAsync(new SchemaExistsQuery("warehouse")));
    }
}
