using Xunit;

namespace AbcDw.Engine.ContractTests;

/// <summary>
/// Running commands as one unit with <see cref="BatchCommand"/>, previewing them with
/// <see cref="PreviewBatchQuery"/>, and describing queries with <see cref="GetQueryColumnsQuery"/>.
/// </summary>
public abstract class BatchContractTests(SqlEngineFixture engine) : SqlContractTests(engine)
{
    private Task<bool> ExistsAsync(SqlObjectName name, SqlObjectKind kind) =>
        Controller.QueryAsync(new ObjectExistsQuery(name, kind));

    private static CreateOrReplaceViewCommand View(SqlObjectName name, string definition) =>
        new(new SqlView { Name = name, Definition = definition });

    // Running a batch

    [Fact]
    public async Task EveryCommandIsAppliedAndLaterCommandsSeeEarlierOnes()
    {
        var table = new SqlObjectName("warehouse", Unique("orders"));
        var view = new SqlObjectName("transform", Unique("v_orders"));

        // The view reads the table, and the alter changes it: both need the table to exist already.
        await Controller.ExecuteAsync(new BatchCommand(
        [
            new CreateTableCommand(OrdersTable(table)),
            View(view, $"SELECT order_id, amount FROM {table.Schema}.{table.Name}"),
            new AlterTableCommand(table)
            {
                AddColumns = [new SqlColumn { Name = new("region"), DataKind = SqlDataKind.String }],
            },
        ]));

        Assert.True(await ExistsAsync(view, SqlObjectKind.View));
        var created = await Controller.QueryAsync(new GetTableQuery(table));
        Assert.Equal(
            new[] { "order_id", "customer", "amount", "ordered_on", "region" },
            ColumnNames(created!.Columns));
    }

    [Fact]
    public async Task FailedBatchChangesNothingAndNamesTheCommandThatFailed()
    {
        var first = new SqlObjectName("warehouse", Unique("first"));
        var view = new SqlObjectName("transform", Unique("v_broken"));
        var last = new SqlObjectName("warehouse", Unique("last"));
        var broken = View(view, $"SELECT no_such_column FROM {first.Schema}.{first.Name}");

        var error = await Assert.ThrowsAsync<SqlBatchException>(() => Controller.ExecuteAsync(new BatchCommand(
        [
            new CreateTableCommand(OrdersTable(first)),
            broken,
            new CreateTableCommand(OrdersTable(last)),
        ])));

        Assert.Equal(1, error.Failure.CommandIndex);
        Assert.Same(broken, error.Failure.Command);
        Assert.Contains("no_such_column", error.Failure.Reason);
        Assert.Contains("Command 2 of 3", error.Message);
        Assert.NotNull(error.InnerException);

        // The table created before the failure is gone again, and the one after was never made.
        Assert.False(await ExistsAsync(first, SqlObjectKind.Table));
        Assert.False(await ExistsAsync(view, SqlObjectKind.View));
        Assert.False(await ExistsAsync(last, SqlObjectKind.Table));
    }

    [Fact]
    public async Task FailedBatchKeepsExistingObjectsAndDataAsTheyWere()
    {
        var table = new SqlObjectName("warehouse", Unique("orders"));
        await Controller.ExecuteAsync(new CreateTableCommand(OrdersTable(table)));
        await Engine.InsertRowsAsync(table, ["order_id", "customer"], [1L, "Ada"]);

        // The drop is valid and would lose data. The second command asks for a column that is not there.
        await Assert.ThrowsAsync<SqlBatchException>(() => Controller.ExecuteAsync(new BatchCommand(
        [
            new AlterTableCommand(table) { DropColumns = [new("customer")] },
            new AlterTableCommand(table) { DropColumns = [new("no_such_column")] },
        ])));

        Assert.Equal(
            new object?[][] { new object?[] { 1L, "Ada" } },
            await RowsAsync(table, "order_id", "customer"));
    }

    [Fact]
    public async Task NestedBatchRunsAsPartOfTheOuterOne()
    {
        var kept = new SqlObjectName("warehouse", Unique("kept"));
        var nested = new SqlObjectName("warehouse", Unique("nested"));

        var error = await Assert.ThrowsAsync<SqlBatchException>(() => Controller.ExecuteAsync(new BatchCommand(
        [
            new CreateTableCommand(OrdersTable(kept)),
            new BatchCommand(
            [
                new CreateTableCommand(OrdersTable(nested)),
                new AlterTableCommand(nested) { DropColumns = [new("no_such_column")] },
            ]),
        ])));

        // Positions count the nested batch's commands in place: 0, then 1 and 2.
        Assert.Equal(2, error.Failure.CommandIndex);
        Assert.False(await ExistsAsync(kept, SqlObjectKind.Table));
        Assert.False(await ExistsAsync(nested, SqlObjectKind.Table));
    }

    [Fact]
    public async Task EmptyBatchDoesNothing()
    {
        await Controller.ExecuteAsync(new BatchCommand([]));

        var preview = await Controller.QueryAsync(new PreviewBatchQuery([]));
        Assert.True(preview.WouldSucceed);
        Assert.Empty(preview.Steps);
    }

    [Fact]
    public async Task ViewCanChangeItsColumnsInsideABatchThatThenContinues()
    {
        var table = new SqlObjectName("warehouse", Unique("orders"));
        var view = new SqlObjectName("transform", Unique("v_orders"));
        var marker = new SqlObjectName("warehouse", Unique("marker"));
        await Controller.ExecuteAsync(new CreateTableCommand(OrdersTable(table)));
        await Controller.ExecuteAsync(View(view, $"SELECT order_id FROM {table.Schema}.{table.Name}"));

        // Some engines must drop and re-create the view for this. The batch has to carry on afterwards.
        await Controller.ExecuteAsync(new BatchCommand(
        [
            View(view, $"SELECT customer, amount FROM {table.Schema}.{table.Name}"),
            new CreateTableCommand(OrdersTable(marker)),
        ]));

        var replaced = await Controller.QueryAsync(new GetViewQuery(view));
        Assert.Equal(new[] { "customer", "amount" }, ColumnNames(replaced!.Columns));
        Assert.True(await ExistsAsync(marker, SqlObjectKind.Table));
    }

    // Previewing a batch

    [Fact]
    public async Task PreviewListsEachCommandWithItsStatementsAndChangesNothing()
    {
        var table = new SqlObjectName("warehouse", Unique("orders"));
        var view = new SqlObjectName("transform", Unique("v_orders"));
        var create = new CreateTableCommand(OrdersTable(table));
        var createView = View(view, $"SELECT order_id FROM {table.Schema}.{table.Name}");

        var preview = await Controller.QueryAsync(new PreviewBatchQuery([create, createView]));

        Assert.True(preview.WouldSucceed);
        Assert.Null(preview.Failure);
        Assert.Equal(2, preview.Steps.Count);
        Assert.Same(create, preview.Steps[0].Command);
        Assert.Same(createView, preview.Steps[1].Command);
        Assert.Equal(
            $"Create table {table.Schema}.{table.Name} with columns order_id, customer, amount, ordered_on",
            preview.Steps[0].Description);
        Assert.Equal($"Create or replace view {view.Schema}.{view.Name}", preview.Steps[1].Description);
        Assert.Contains("CREATE TABLE", Assert.Single(preview.Steps[0].Statements));
        Assert.Contains(view.Name, Assert.Single(preview.Steps[1].Statements));

        // Nothing was kept.
        Assert.False(await ExistsAsync(table, SqlObjectKind.Table));
        Assert.False(await ExistsAsync(view, SqlObjectKind.View));
    }

    [Fact]
    public async Task PreviewReportsTheCommandThatWouldFailWithoutThrowing()
    {
        var table = new SqlObjectName("warehouse", Unique("orders"));
        var view = new SqlObjectName("transform", Unique("v_broken"));
        var broken = View(view, $"SELECT no_such_column FROM {table.Schema}.{table.Name}");

        var preview = await Controller.QueryAsync(new PreviewBatchQuery(
        [
            new CreateTableCommand(OrdersTable(table)),
            broken,
            new DropObjectCommand(table, SqlObjectKind.Table),
        ]));

        Assert.False(preview.WouldSucceed);
        Assert.NotNull(preview.Failure);
        Assert.Equal(1, preview.Failure.CommandIndex);
        Assert.Same(broken, preview.Failure.Command);
        Assert.Contains("no_such_column", preview.Failure.Reason);

        // The steps stop at the one that failed, which lists the statement that was rejected.
        Assert.Equal(2, preview.Steps.Count);
        Assert.Contains("no_such_column", Assert.Single(preview.Steps[1].Statements));
        Assert.False(await ExistsAsync(table, SqlObjectKind.Table));
    }

    [Fact]
    public async Task PreviewOfADestructiveBatchLeavesDataInPlace()
    {
        var table = new SqlObjectName("warehouse", Unique("orders"));
        await Controller.ExecuteAsync(new CreateTableCommand(OrdersTable(table)));
        await Engine.InsertRowsAsync(table, ["order_id", "customer"], [1L, "Ada"]);

        var preview = await Controller.QueryAsync(new PreviewBatchQuery(
        [
            new AlterTableCommand(table) { DropColumns = [new("customer")] },
            new DropObjectCommand(table, SqlObjectKind.Table),
        ]));

        Assert.True(preview.WouldSucceed);
        Assert.Equal(
            $"Alter table {table.Schema}.{table.Name}: drop customer",
            preview.Steps[0].Description);
        Assert.Equal(
            new object?[][] { new object?[] { 1L, "Ada" } },
            await RowsAsync(table, "order_id", "customer"));
    }

    // Describing a query

    [Fact]
    public async Task QueryColumnsAreReportedWithoutCreatingAnything()
    {
        var table = new SqlObjectName("warehouse", Unique("orders"));
        await Controller.ExecuteAsync(new CreateTableCommand(OrdersTable(table)));

        var columns = await Controller.QueryAsync(new GetQueryColumnsQuery(
            $"SELECT order_id, customer, amount * 2 AS doubled, ordered_on FROM {table.Schema}.{table.Name};"));

        Assert.Equal(new[] { "order_id", "customer", "doubled", "ordered_on" }, ColumnNames(columns));
        Assert.Equal(
            new[] { SqlDataKind.Int64, SqlDataKind.String, SqlDataKind.Decimal, SqlDataKind.Date },
            DataKinds(columns));
    }

    [Fact]
    public async Task QueryColumnsMatchTheViewCreatedFromTheSameStatement()
    {
        var table = new SqlObjectName("warehouse", Unique("orders"));
        var view = new SqlObjectName("transform", Unique("v_orders"));
        var select = $"SELECT order_id, amount, ordered_on FROM {table.Schema}.{table.Name}";
        await Controller.ExecuteAsync(new CreateTableCommand(OrdersTable(table)));

        var predicted = await Controller.QueryAsync(new GetQueryColumnsQuery(select));
        await Controller.ExecuteAsync(View(view, select));
        var actual = (await Controller.QueryAsync(new GetViewQuery(view)))!.Columns;

        Assert.True(SqlColumnDiff.Between(actual, predicted).IsEmpty);
    }

    [Fact]
    public async Task QueryColumnsHaveTheSizeOfTheTableColumnsTheyPassOn()
    {
        var table = new SqlObjectName("warehouse", Unique("sized"));
        await Controller.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = table,
            Columns =
            [
                new SqlColumn { Name = new("code"), DataKind = SqlDataKind.String, MaxLength = 3, IsNullable = false },
                new SqlColumn { Name = new("label"), DataKind = SqlDataKind.String, MaxLength = 40 },
                new SqlColumn { Name = new("notes"), DataKind = SqlDataKind.String },
                new SqlColumn { Name = new("price"), DataKind = SqlDataKind.Decimal, Precision = 12, Scale = 2 },
                new SqlColumn { Name = new("stock"), DataKind = SqlDataKind.Int32 },
            ],
            KeyColumns = [new("code")],
        }));
        var view = new SqlObjectName("transform", Unique("v_sized"));
        await Controller.ExecuteAsync(View(view, $"SELECT code, label, notes, price, stock FROM {table.Schema}.{table.Name}"));

        // Asked of the table and of a view over it, which is how a dataset is read.
        foreach (var from in new[] { table, view })
        {
            var columns = await Controller.QueryAsync(new GetQueryColumnsQuery(
                $"SELECT code, label, notes, price, stock FROM {from.Schema}.{from.Name}"));

            Assert.Equal([3, 40, null, null, null], columns.Select(column => column.MaxLength));
            Assert.Equal([null, null, null, 12, null], columns.Select(column => column.Precision));
            Assert.Equal([null, null, null, 2, null], columns.Select(column => column.Scale));
        }
    }

    [Fact]
    public async Task QueryColumnsNeverHaveASizeThatAColumnOfATableCannotHave()
    {
        var table = new SqlObjectName("warehouse", Unique("orders"));
        await Controller.ExecuteAsync(new CreateTableCommand(OrdersTable(table)));

        var columns = await Controller.QueryAsync(new GetQueryColumnsQuery(
            $"SELECT order_id, customer, amount * amount AS squared, amount / 3 AS third FROM {table.Schema}.{table.Name}"));

        // Whatever an engine works out for a computed column, a table could be created from it.
        SqlColumnRules.Check(new SqlTable { Name = table, Columns = columns, KeyColumns = [new("order_id")] });
        Assert.All(columns, column => Assert.Equal(column.Precision is null, column.Scale is null));
    }

    [Theory]
    [InlineData("SELECT 1", "every column needs a name|cannot be used")]
    [InlineData("SELECT order_id, order_id FROM {0}", "more than one column named 'order_id'")]
    [InlineData("SELECT order_id AS amount, AMOUNT FROM {0}", "more than one column named")]
    public async Task AQueryWhoseColumnsCannotBeToldApartByNameIsRejected(string select, string reason)
    {
        var table = new SqlObjectName("warehouse", Unique("orders"));
        await Controller.ExecuteAsync(new CreateTableCommand(OrdersTable(table)));

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Controller.QueryAsync(
            new GetQueryColumnsQuery(string.Format(select, $"{table.Schema}.{table.Name}"))));

        Assert.StartsWith("The query is not valid: ", error.Message);
        Assert.Matches(reason, error.Message);
    }

    [Fact]
    public async Task NoPartOfTextThatHoldsMoreThanOneStatementIsRunWhenItIsDescribed()
    {
        var victim = new SqlObjectName("warehouse", Unique("victim"));
        await Controller.ExecuteAsync(new CreateTableCommand(OrdersTable(victim)));
        var text = $"SELECT 1 AS a; DROP TABLE {victim.Schema}.{victim.Name}";

        // One engine refuses the text and another describes its first statement.
        try
        {
            var columns = await Controller.QueryAsync(new GetQueryColumnsQuery(text));
            Assert.Equal(["a"], ColumnNames(columns));
        }
        catch (InvalidOperationException refusal)
        {
            Assert.StartsWith("The query is not valid: ", refusal.Message);
        }

        Assert.True(await Controller.QueryAsync(new ObjectExistsQuery(victim, SqlObjectKind.Table)));
    }

    [Fact]
    public async Task InvalidQueryIsRejectedWithTheDatabaseReason()
    {
        var table = new SqlObjectName("warehouse", Unique("orders"));
        await Controller.ExecuteAsync(new CreateTableCommand(OrdersTable(table)));

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Controller.QueryAsync(
            new GetQueryColumnsQuery($"SELECT no_such_column FROM {table.Schema}.{table.Name}")));

        Assert.Contains("no_such_column", error.Message);
    }

    // The transformation scenario

    /// <summary>The names of one transformation's SQL objects, and the batch that updates them together.</summary>
    private sealed record Transformation(
        SqlObjectName Staging,
        SqlObjectName InputView,
        SqlObjectName OutputTable,
        SqlObjectName LoadProcedure)
    {
        /// <summary>
        /// Builds the batch that moves the transformation to a new view definition: replace the
        /// view, bring the output table in line, and rewrite the load procedure.
        /// </summary>
        public async Task<BatchCommand> UpdateToAsync(ISqlDbController controller, string select)
        {
            var desired = await controller.QueryAsync(new GetQueryColumnsQuery(select));
            var table = await controller.QueryAsync(new GetTableQuery(OutputTable));
            var diff = SqlColumnDiff.Between(table!.Columns, desired);
            var columnList = string.Join(", ", desired.Select(column => column.Name.Name));

            return new BatchCommand(
            [
                new CreateOrReplaceViewCommand(new SqlView { Name = InputView, Definition = select }),
                new AlterTableCommand(OutputTable)
                {
                    AddColumns = diff.Added,
                    DropColumns = diff.Removed.Select(column => column.Name).ToArray(),
                },
                new CreateOrReplaceProcedureCommand(new SqlProcedure
                {
                    Name = LoadProcedure,
                    Definition =
                        $"DELETE FROM {OutputTable.Schema}.{OutputTable.Name}; " +
                        $"INSERT INTO {OutputTable.Schema}.{OutputTable.Name} ({columnList}) " +
                        $"SELECT {columnList} FROM {InputView.Schema}.{InputView.Name};",
                }),
            ]);
        }
    }

    /// <summary>Sets up a transformation whose view selects order_id, customer, and amount, already loaded.</summary>
    private async Task<Transformation> CreateTransformationAsync()
    {
        var id = Unique("sales");
        var transformation = new Transformation(
            Staging: new SqlObjectName("warehouse", $"staging_{id}"),
            InputView: new SqlObjectName("transform", $"v_input_{id}"),
            OutputTable: new SqlObjectName("warehouse", id),
            LoadProcedure: new SqlObjectName("transform", $"up_load_{id}"));

        await Controller.ExecuteAsync(new CreateTableCommand(OrdersTable(transformation.Staging)));
        await Engine.InsertRowsAsync(
            transformation.Staging,
            ["order_id", "customer", "amount", "ordered_on"],
            [1L, "Ada", 10.50m, new DateOnly(2026, 1, 5)],
            [2L, "Grace", 20.00m, new DateOnly(2026, 1, 6)]);

        var select =
            $"SELECT order_id, customer, amount FROM {transformation.Staging.Schema}.{transformation.Staging.Name}";
        var columns = await Controller.QueryAsync(new GetQueryColumnsQuery(select));
        await Controller.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = transformation.OutputTable,
            Columns = columns,
            KeyColumns = [new("order_id")],
        }));
        await Controller.ExecuteAsync(await transformation.UpdateToAsync(Controller, select));
        await Controller.ExecuteAsync(new ExecuteProcedureCommand(transformation.LoadProcedure));
        return transformation;
    }

    [Fact]
    public async Task TransformationUpdateIsPreviewedThenAppliedAsOneUnit()
    {
        var transformation = await CreateTransformationAsync();
        var staging = transformation.Staging;

        // The engineer edits the view: customer goes, ordered_on and a computed column arrive.
        var update = await transformation.UpdateToAsync(
            Controller,
            $"SELECT order_id, amount, ordered_on, amount * 2 AS doubled FROM {staging.Schema}.{staging.Name}");

        var preview = await Controller.QueryAsync(new PreviewBatchQuery(update.Commands));

        Assert.True(preview.WouldSucceed);
        Assert.Equal(3, preview.Steps.Count);
        Assert.Equal(
            $"Alter table {transformation.OutputTable.Schema}.{transformation.OutputTable.Name}: " +
            "add ordered_on, doubled; drop customer",
            preview.Steps[1].Description);
        Assert.All(preview.Steps, step => Assert.NotEmpty(step.Statements));

        // The preview kept nothing: the table still has its old columns and rows.
        Assert.Equal(
            new object?[][] { new object?[] { 1L, "Ada" }, new object?[] { 2L, "Grace" } },
            await RowsAsync(transformation.OutputTable, "order_id", "customer"));

        await Controller.ExecuteAsync(update);
        await Controller.ExecuteAsync(new ExecuteProcedureCommand(transformation.LoadProcedure));

        var table = await Controller.QueryAsync(new GetTableQuery(transformation.OutputTable));
        Assert.Equal(new[] { "order_id", "amount", "ordered_on", "doubled" }, ColumnNames(table!.Columns));
        Assert.Equal(
            new object?[][]
            {
                new object?[] { 1L, 10.50m, new DateOnly(2026, 1, 5), 21.00m },
                new object?[] { 2L, 20.00m, new DateOnly(2026, 1, 6), 40.00m },
            },
            await RowsAsync(transformation.OutputTable, "order_id", "amount", "ordered_on", "doubled"));
    }

    [Fact]
    public async Task TransformationUpdateThatFailsPartWayLeavesEverythingAsItWas()
    {
        var transformation = await CreateTransformationAsync();
        var staging = transformation.Staging;
        var update = await transformation.UpdateToAsync(
            Controller,
            $"SELECT order_id, amount, ordered_on FROM {staging.Schema}.{staging.Name}");

        // Someone else drops ordered_on from the source after the update was planned, so the
        // new view definition is no longer valid by the time the batch runs.
        await Controller.ExecuteAsync(new AlterTableCommand(staging) { DropColumns = [new("ordered_on")] });

        var preview = await Controller.QueryAsync(new PreviewBatchQuery(update.Commands));
        Assert.False(preview.WouldSucceed);
        Assert.Equal(0, preview.Failure!.CommandIndex);
        Assert.Contains("ordered_on", preview.Failure.Reason);

        var error = await Assert.ThrowsAsync<SqlBatchException>(() => Controller.ExecuteAsync(update));
        Assert.Equal(0, error.Failure.CommandIndex);

        // The view, the table, and its data are untouched, and the old load still works.
        var view = await Controller.QueryAsync(new GetViewQuery(transformation.InputView));
        Assert.Equal(new[] { "order_id", "customer", "amount" }, ColumnNames(view!.Columns));
        await Controller.ExecuteAsync(new ExecuteProcedureCommand(transformation.LoadProcedure));
        Assert.Equal(
            new object?[][] { new object?[] { 1L, "Ada", 10.50m }, new object?[] { 2L, "Grace", 20.00m } },
            await RowsAsync(transformation.OutputTable, "order_id", "customer", "amount"));
    }
}
