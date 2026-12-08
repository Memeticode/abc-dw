using Xunit;

namespace AbcDw.Engine.ContractTests;

public abstract class ViewContractTests(SqlEngineFixture engine) : SqlContractTests(engine)
{
    [Fact]
    public async Task CreatedViewReadsBackWithColumnsFromTheDatabase()
    {
        var table = new SqlObjectName("warehouse", Unique("orders"));
        var view = new SqlObjectName("transform", Unique("v_orders"));
        await Controller.ExecuteAsync(new CreateTableCommand(OrdersTable(table)));

        await Controller.ExecuteAsync(new CreateOrReplaceViewCommand(new SqlView
        {
            Name = view,
            Definition = $"SELECT order_id, amount FROM {table.Schema}.{table.Name}",
        }));

        Assert.True(await Controller.QueryAsync(new ObjectExistsQuery(view, SqlObjectKind.View)));

        var actual = await Controller.QueryAsync(new GetViewQuery(view));
        Assert.NotNull(actual);
        Assert.Equal(new[] { "order_id", "amount" }, ColumnNames(actual.Columns));
        Assert.Equal(new[] { SqlDataKind.Int64, SqlDataKind.Decimal }, DataKinds(actual.Columns));
    }

    [Fact]
    public async Task MissingViewReadsBackAsNull()
    {
        var view = new SqlObjectName("transform", Unique("missing"));

        Assert.Null(await Controller.QueryAsync(new GetViewQuery(view)));
    }

    [Fact]
    public async Task ReplacingAViewChangesItsColumns()
    {
        var table = new SqlObjectName("warehouse", Unique("orders"));
        var view = new SqlObjectName("transform", Unique("v_orders"));
        await Controller.ExecuteAsync(new CreateTableCommand(OrdersTable(table)));
        await Controller.ExecuteAsync(new CreateOrReplaceViewCommand(new SqlView
        {
            Name = view,
            Definition = $"SELECT order_id FROM {table.Schema}.{table.Name}",
        }));

        await Controller.ExecuteAsync(new CreateOrReplaceViewCommand(new SqlView
        {
            Name = view,
            Definition = $"SELECT customer, ordered_on FROM {table.Schema}.{table.Name}",
        }));

        var actual = await Controller.QueryAsync(new GetViewQuery(view));
        Assert.NotNull(actual);
        Assert.Equal(new[] { "customer", "ordered_on" }, ColumnNames(actual.Columns));
    }

    // A definition can be text that a person wrote, so it must not be able to carry a statement
    // of its own behind the view's SELECT.

    [Theory]
    [InlineData("SELECT 1 AS a; DROP TABLE {0}")]
    [InlineData("SELECT 1 AS a; DROP TABLE {0};")]
    [InlineData("SELECT 1 AS a;\nDROP TABLE {0}; SELECT 2 AS b")]
    [InlineData("SELECT 1 AS a\nDROP TABLE {0}")]
    public async Task ADefinitionThatHoldsASecondStatementIsRefusedAndNoneOfItIsRun(string definition)
    {
        var victim = new SqlObjectName("warehouse", Unique("victim"));
        var view = new SqlObjectName("transform", Unique("v_two"));
        await Controller.ExecuteAsync(new CreateTableCommand(OrdersTable(victim)));
        var command = new CreateOrReplaceViewCommand(new SqlView
        {
            Name = view,
            Definition = string.Format(definition, Controller.Dialect.Quote(victim)),
        });

        var refusal = await Assert.ThrowsAnyAsync<Exception>(() => Controller.ExecuteAsync(command));
        var inBatch = await Assert.ThrowsAsync<SqlBatchException>(() => Controller.ExecuteAsync(new BatchCommand([command])));
        var preview = await Controller.QueryAsync(new PreviewBatchQuery([command]));

        Assert.True(
            refusal is InvalidOperationException or System.Data.Common.DbException,
            $"Refused with {refusal.GetType().Name}: {refusal.Message}");
        Assert.Equal(0, inBatch.Failure.CommandIndex);
        Assert.False(preview.WouldSucceed);
        Assert.True(await Controller.QueryAsync(new ObjectExistsQuery(victim, SqlObjectKind.Table)));
        Assert.False(await Controller.QueryAsync(new ObjectExistsQuery(view, SqlObjectKind.View)));
    }

    [Fact]
    public async Task ADefinitionCanEndWithASemicolonAndHaveOneInsideTextOrAComment()
    {
        var view = new SqlObjectName("transform", Unique("v_semicolons"));

        await Controller.ExecuteAsync(new CreateOrReplaceViewCommand(new SqlView
        {
            Name = view,
            Definition = "SELECT 'a; b' AS quoted, 1 AS one /* not; a statement */ -- nor; this\n;",
        }));
        await Controller.ExecuteAsync(new CreateOrReplaceViewCommand(new SqlView
        {
            Name = view,
            Definition = "SELECT 'c; d' AS quoted, 2 AS two;",
        }));

        Assert.Equal(new object?[][] { ["c; d", 2] }, await RowsAsync(view, "quoted", "two"));
    }

    [Fact]
    public async Task ViewDependenciesListTheTablesItReads()
    {
        var orders = new SqlObjectName("warehouse", Unique("orders"));
        var returns = new SqlObjectName("warehouse", Unique("returns"));
        var view = new SqlObjectName("transform", Unique("v_net_orders"));
        await Controller.ExecuteAsync(new CreateTableCommand(OrdersTable(orders)));
        await Controller.ExecuteAsync(new CreateTableCommand(OrdersTable(returns)));
        await Controller.ExecuteAsync(new CreateOrReplaceViewCommand(new SqlView
        {
            Name = view,
            Definition =
                $"SELECT o.order_id FROM {orders.Schema}.{orders.Name} o " +
                $"LEFT JOIN {returns.Schema}.{returns.Name} r ON r.order_id = o.order_id " +
                "WHERE r.order_id IS NULL",
        }));

        var dependencies = await Controller.QueryAsync(new GetViewDependenciesQuery(view));

        Assert.Equal(
            new[] { orders, returns }.OrderBy(name => name.Name),
            dependencies.OrderBy(name => name.Name));
    }
}
