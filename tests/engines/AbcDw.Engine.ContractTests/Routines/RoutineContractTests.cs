using Xunit;

namespace AbcDw.Engine.ContractTests;

/// <summary>Procedures and functions.</summary>
public abstract class RoutineContractTests(SqlEngineFixture engine) : SqlContractTests(engine)
{
    // Procedures

    [Fact]
    public async Task UserWrittenProcedureRunsItsBody()
    {
        var table = new SqlObjectName("warehouse", Unique("orders"));
        var procedure = new SqlObjectName("transform", Unique("up_seed"));
        await Controller.ExecuteAsync(new CreateTableCommand(OrdersTable(table)));

        await Controller.ExecuteAsync(new CreateOrReplaceProcedureCommand(new SqlProcedure
        {
            Name = procedure,
            Definition = $"INSERT INTO {table.Schema}.{table.Name} (order_id, customer) VALUES (1, 'Ada');",
        }));
        await Controller.ExecuteAsync(new ExecuteProcedureCommand(procedure));

        Assert.True(await Controller.QueryAsync(new ObjectExistsQuery(procedure, SqlObjectKind.Procedure)));
        Assert.Equal(
            new object?[][] { new object?[] { 1L, "Ada" } },
            await RowsAsync(table, "order_id", "customer"));
    }

    [Fact]
    public async Task UserWrittenProcedureReadsBackWithItsBody()
    {
        var table = new SqlObjectName("warehouse", Unique("orders"));
        var procedure = new SqlObjectName("transform", Unique("up_seed"));
        var body = $"INSERT INTO {table.Schema}.{table.Name} (order_id) VALUES (1);";
        await Controller.ExecuteAsync(new CreateOrReplaceProcedureCommand(new SqlProcedure
        {
            Name = procedure,
            Definition = body,
        }));

        var actual = await Controller.QueryAsync(new GetProcedureQuery(procedure));

        Assert.NotNull(actual);
        Assert.Equal(procedure, actual.Name);
        Assert.Empty(actual.Parameters);
        Assert.Equal(body, actual.Definition);
    }

    [Fact]
    public async Task MissingProcedureAndFunctionReadBackAsNull()
    {
        var name = new SqlObjectName("transform", Unique("missing"));

        Assert.Null(await Controller.QueryAsync(new GetProcedureQuery(name)));
        Assert.Null(await Controller.QueryAsync(new GetFunctionQuery(name)));
    }

    // Functions

    [Fact]
    public async Task FunctionReturningRowsReadsBackWithItsParametersAndColumns()
    {
        var table = new SqlObjectName("warehouse", Unique("orders"));
        var function = new SqlObjectName("warehouse", Unique("fn_large_orders"));
        await Controller.ExecuteAsync(new CreateTableCommand(OrdersTable(table)));
        await Engine.InsertRowsAsync(
            table,
            ["order_id", "amount"],
            [1L, 5m],
            [2L, 50m]);

        await Controller.ExecuteAsync(new CreateOrReplaceFunctionCommand(new SqlFunction
        {
            Name = function,
            Parameters = [new SqlRoutineParameter { Name = "minimum", DataKind = SqlDataKind.Decimal }],
            ReturnColumns =
            [
                new SqlColumn { Name = new("order_id"), DataKind = SqlDataKind.Int64 },
                new SqlColumn { Name = new("amount"), DataKind = SqlDataKind.Decimal },
            ],
            Definition =
                $"SELECT o.order_id, o.amount FROM {table.Schema}.{table.Name} o " +
                $"WHERE o.amount >= {Engine.ParameterReference("minimum")}",
        }));

        Assert.True(await Controller.QueryAsync(new ObjectExistsQuery(function, SqlObjectKind.Function)));
        Assert.False(await Controller.QueryAsync(new ObjectExistsQuery(function, SqlObjectKind.Procedure)));

        var actual = await Controller.QueryAsync(new GetFunctionQuery(function));
        Assert.NotNull(actual);
        Assert.Equal(new[] { "minimum" }, actual.Parameters.Select(parameter => parameter.Name).ToArray());
        Assert.Equal(
            new[] { SqlDataKind.Decimal },
            actual.Parameters.Select(parameter => parameter.DataKind).ToArray());
        Assert.Equal(new[] { "order_id", "amount" }, ColumnNames(actual.ReturnColumns));
        Assert.Null(actual.ReturnKind);

        // Call the function through a view, which is the engine-neutral way to read its rows.
        var view = new SqlObjectName("transform", Unique("v_large_orders"));
        await Controller.ExecuteAsync(new CreateOrReplaceViewCommand(new SqlView
        {
            Name = view,
            Definition = $"SELECT f.order_id FROM {function.Schema}.{function.Name}(10) f",
        }));
        Assert.Equal(new object?[][] { new object?[] { 2L } }, await RowsAsync(view, "order_id"));
    }

    [Fact]
    public async Task ReplacingAFunctionCanChangeItsReturnType()
    {
        var function = new SqlObjectName("warehouse", Unique("fn_answer"));
        await Controller.ExecuteAsync(new CreateOrReplaceFunctionCommand(new SqlFunction
        {
            Name = function,
            ReturnKind = SqlDataKind.Int64,
            Definition = "SELECT CAST(42 AS bigint)",
        }));

        await Controller.ExecuteAsync(new CreateOrReplaceFunctionCommand(new SqlFunction
        {
            Name = function,
            ReturnKind = SqlDataKind.String,
            Definition = "SELECT 'forty-two'",
        }));

        var actual = await Controller.QueryAsync(new GetFunctionQuery(function));
        Assert.NotNull(actual);
        Assert.Equal(SqlDataKind.String, actual.ReturnKind);
        Assert.Empty(actual.ReturnColumns);
    }

    // Reading the rows of a function

    /// <summary>An orders table of three orders and a function that returns the ones of 20 or more.</summary>
    private async Task<(SqlObjectName Orders, SqlObjectName Function)> CreateLargeOrdersFunctionAsync()
    {
        var table = new SqlObjectName("warehouse", Unique("orders"));
        var function = new SqlObjectName("warehouse", Unique("fn_large_orders"));
        await Controller.ExecuteAsync(new CreateTableCommand(OrdersTable(table)));
        await Engine.InsertRowsAsync(table, ["order_id", "amount"], [1L, 5m], [2L, 50m], [3L, 20m]);
        await Controller.ExecuteAsync(new CreateOrReplaceFunctionCommand(new SqlFunction
        {
            Name = function,
            ReturnColumns =
            [
                new SqlColumn { Name = new("order_id"), DataKind = SqlDataKind.Int64 },
                new SqlColumn { Name = new("amount"), DataKind = SqlDataKind.Decimal },
            ],
            Definition = $"SELECT o.order_id, o.amount FROM {table.Schema}.{table.Name} o WHERE o.amount >= 20",
        }));
        return (table, function);
    }

    [Fact]
    public async Task TheRowsAFunctionReturnsAreReadWithItsColumns()
    {
        var (_, function) = await CreateLargeOrdersFunctionAsync();

        var rows = await Controller.QueryAsync(new GetFunctionRowsQuery(function));

        Assert.Equal(new[] { "order_id", "amount" }, ColumnNames(rows.Columns));
        Assert.Equal(new[] { SqlDataKind.Int64, SqlDataKind.Decimal }, DataKinds(rows.Columns));
        Assert.Equal(2, rows.TotalRowCount);
        Assert.Equal(
            new object?[][] { new object?[] { 2L, 50m }, new object?[] { 3L, 20m } },
            rows.Rows.Select(row => row.ToArray()).OrderBy(row => (long)row[0]!).ToArray());
    }

    [Fact]
    public async Task NoMoreRowsOfAFunctionAreReadThanAskedForAndAllOfThemAreCounted()
    {
        var (_, function) = await CreateLargeOrdersFunctionAsync();

        var rows = await Controller.QueryAsync(new GetFunctionRowsQuery(function, limit: 1));

        Assert.Single(rows.Rows);
        Assert.Equal(2, rows.TotalRowCount);
        Assert.Throws<ArgumentOutOfRangeException>(() => new GetFunctionRowsQuery(function, limit: 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new GetFunctionRowsQuery(function, GetRowsQuery.MaxLimit + 1));
    }

    [Fact]
    public async Task AFunctionReadInsideABatchSeesWhatTheBatchHasChanged()
    {
        var (orders, function) = await CreateLargeOrdersFunctionAsync();

        await using (var batch = await Controller.BeginBatchAsync())
        {
            await batch.ExecuteAsync(new InsertRowsCommand(orders, [new("order_id"), new("amount")], [[4L, 99m]]));
            Assert.Equal(3, (await batch.QueryAsync(new GetFunctionRowsQuery(function))).TotalRowCount);
        }

        Assert.Equal(2, (await Controller.QueryAsync(new GetFunctionRowsQuery(function))).TotalRowCount);
    }

    [Fact]
    public async Task AFunctionThatReturnsNoRowsReadsBackEmpty()
    {
        var function = new SqlObjectName("warehouse", Unique("fn_nothing"));
        await Controller.ExecuteAsync(new CreateOrReplaceFunctionCommand(new SqlFunction
        {
            Name = function,
            ReturnColumns = [new SqlColumn { Name = new("note"), DataKind = SqlDataKind.String }],
            Definition = "SELECT CAST(NULL AS varchar(20)) AS note WHERE 1 = 0",
        }));

        var rows = await Controller.QueryAsync(new GetFunctionRowsQuery(function));

        Assert.Empty(rows.Rows);
        Assert.Equal(0, rows.TotalRowCount);
        Assert.Equal(new[] { "note" }, ColumnNames(rows.Columns));
    }

    [Fact]
    public async Task OnlyAFunctionThatTakesNothingAndReturnsRowsCanBeReadForItsRows()
    {
        var missing = new SqlObjectName("warehouse", Unique("fn_missing"));
        var scalar = new SqlObjectName("warehouse", Unique("fn_answer"));
        var parameterized = new SqlObjectName("warehouse", Unique("fn_double"));
        await Controller.ExecuteAsync(new CreateOrReplaceFunctionCommand(new SqlFunction
        {
            Name = scalar,
            ReturnKind = SqlDataKind.Int64,
            Definition = "SELECT CAST(42 AS bigint)",
        }));
        await Controller.ExecuteAsync(new CreateOrReplaceFunctionCommand(new SqlFunction
        {
            Name = parameterized,
            Parameters = [new SqlRoutineParameter { Name = "n", DataKind = SqlDataKind.Int64 }],
            ReturnColumns = [new SqlColumn { Name = new("doubled"), DataKind = SqlDataKind.Int64 }],
            Definition = $"SELECT {Engine.ParameterReference("n")} * 2 AS doubled",
        }));

        var none = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Controller.QueryAsync(new GetFunctionRowsQuery(missing)));
        var single = await Assert.ThrowsAsync<ArgumentException>(
            () => Controller.QueryAsync(new GetFunctionRowsQuery(scalar)));
        var needy = await Assert.ThrowsAsync<ArgumentException>(
            () => Controller.QueryAsync(new GetFunctionRowsQuery(parameterized)));

        Assert.Equal($"Cannot read rows because function {missing.Schema}.{missing.Name} does not exist.", none.Message);
        Assert.Equal($"Function {scalar.Schema}.{scalar.Name} returns a single value, not rows.", single.Message);
        Assert.Equal(
            $"Function {parameterized.Schema}.{parameterized.Name} takes parameters, so its rows cannot be read without them.",
            needy.Message);
    }
}
