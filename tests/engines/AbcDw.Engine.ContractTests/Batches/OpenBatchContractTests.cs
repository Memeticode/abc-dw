using System.Data.Common;
using Xunit;

namespace AbcDw.Engine.ContractTests;

/// <summary>
/// Running commands and queries one at a time through an <see cref="ISqlBatch"/>, where a
/// query sees what the batch has changed so far.
/// </summary>
public abstract class OpenBatchContractTests(SqlEngineFixture engine) : SqlContractTests(engine)
{
    private static readonly SqlColumnName[] OrderColumns = [new("order_id"), new("customer")];

    private async Task<SqlObjectName> CreateOrdersAsync()
    {
        var name = new SqlObjectName("warehouse", Unique("orders"));
        await Controller.ExecuteAsync(new CreateTableCommand(OrdersTable(name)));
        return name;
    }

    private static InsertRowsCommand Insert(SqlObjectName table, params object?[][] rows) =>
        new(table, OrderColumns, rows);

    private static GetRowsQuery AllRows(SqlObjectName table) =>
        new(table, GetRowsQuery.MaxLimit) { Columns = OrderColumns };

    [Fact]
    public async Task QueryInsideTheBatchSeesItsChangesAndCommitKeepsThem()
    {
        var orders = await CreateOrdersAsync();
        await Engine.InsertRowsAsync(orders, ["order_id", "customer"], [1L, "Ada"]);

        await using (var batch = await Controller.BeginBatchAsync())
        {
            await batch.ExecuteAsync(Insert(orders, [2L, "Grace"]));
            await batch.ExecuteAsync(new UpdateRowsCommand(orders, [new SqlColumnValue(new("customer"), "Ada L.")])
            {
                Filters = [new SqlFilter(new("order_id"), SqlFilterOperator.Equal, 1L)],
            });

            var seen = await batch.QueryAsync(AllRows(orders));
            Assert.Equal(2, seen.TotalRowCount);
            Assert.Equal(
                new object?[][] { new object?[] { 1L, "Ada L." }, new object?[] { 2L, "Grace" } },
                seen.Rows.Select(row => row.ToArray()).ToArray());

            await batch.CommitAsync();
        }

        Assert.Equal(
            new object?[][] { new object?[] { 1L, "Ada L." }, new object?[] { 2L, "Grace" } },
            await RowsAsync(orders, "order_id", "customer"));
    }

    [Fact]
    public async Task BatchThatIsNotCommittedLeavesNothingBehind()
    {
        var orders = new SqlObjectName("warehouse", Unique("orders"));

        await using (var batch = await Controller.BeginBatchAsync())
        {
            await batch.ExecuteAsync(new CreateTableCommand(OrdersTable(orders)));
            await batch.ExecuteAsync(Insert(orders, [1L, "Ada"]));

            // The table and its row are there as far as the batch is concerned.
            Assert.NotNull(await batch.QueryAsync(new GetTableQuery(orders)));
            Assert.Equal(1, (await batch.QueryAsync(AllRows(orders))).TotalRowCount);
        }

        Assert.False(await Controller.QueryAsync(new ObjectExistsQuery(orders, SqlObjectKind.Table)));
    }

    [Fact]
    public async Task FailedCommandUndoesTheBatchAndEndsIt()
    {
        var orders = await CreateOrdersAsync();
        await Engine.InsertRowsAsync(orders, ["order_id", "customer"], [1L, "Ada"]);

        await using var batch = await Controller.BeginBatchAsync();
        await batch.ExecuteAsync(Insert(orders, [2L, "Grace"]));

        // The key 1 is already there.
        await AssertBreaksAsync(SqlConstraintKind.DuplicateKey, () => batch.ExecuteAsync(Insert(orders, [1L, "Again"])));

        await Assert.ThrowsAsync<InvalidOperationException>(() => batch.ExecuteAsync(Insert(orders, [3L, "Edsger"])));
        await Assert.ThrowsAsync<InvalidOperationException>(() => batch.QueryAsync(AllRows(orders)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => batch.CommitAsync());
        Assert.Equal(
            new object?[][] { new object?[] { 1L, "Ada" } },
            await RowsAsync(orders, "order_id", "customer"));
    }

    [Fact]
    public async Task FailedQueryUndoesTheBatchAndEndsIt()
    {
        var orders = await CreateOrdersAsync();

        await using var batch = await Controller.BeginBatchAsync();
        await batch.ExecuteAsync(Insert(orders, [1L, "Ada"]));

        var missing = new SqlObjectName("warehouse", Unique("missing"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => batch.QueryAsync(AllRows(missing)));

        await Assert.ThrowsAsync<InvalidOperationException>(() => batch.CommitAsync());
        Assert.Empty(await RowsAsync(orders, "order_id", "customer"));
    }

    [Fact]
    public async Task CommittedBatchCannotBeUsedAgain()
    {
        var orders = await CreateOrdersAsync();

        await using var batch = await Controller.BeginBatchAsync();
        await batch.ExecuteAsync(Insert(orders, [1L, "Ada"]));
        await batch.CommitAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() => batch.ExecuteAsync(Insert(orders, [2L, "Grace"])));
        await Assert.ThrowsAsync<InvalidOperationException>(() => batch.CommitAsync());
        Assert.Single(await RowsAsync(orders, "order_id", "customer"));
    }

    [Fact]
    public async Task BatchCommandInsideTheBatchJoinsIt()
    {
        var orders = await CreateOrdersAsync();

        await using (var batch = await Controller.BeginBatchAsync())
        {
            await batch.ExecuteAsync(new BatchCommand([Insert(orders, [1L, "Ada"]), Insert(orders, [2L, "Grace"])]));
            Assert.Equal(2, (await batch.QueryAsync(AllRows(orders))).TotalRowCount);
        }

        // The batch was not committed, so the rows of the batch command inside it are gone too.
        Assert.Empty(await RowsAsync(orders, "order_id", "customer"));
    }

    [Fact]
    public async Task FailedBatchCommandInsideTheBatchUndoesAllOfIt()
    {
        var orders = await CreateOrdersAsync();

        await using var batch = await Controller.BeginBatchAsync();
        await batch.ExecuteAsync(Insert(orders, [1L, "Ada"]));

        var error = await Assert.ThrowsAsync<SqlBatchException>(() => batch.ExecuteAsync(
            new BatchCommand([Insert(orders, [2L, "Grace"]), Insert(orders, [2L, "Again"])])));
        Assert.Equal(1, error.Failure.CommandIndex);

        await Assert.ThrowsAsync<InvalidOperationException>(() => batch.CommitAsync());
        Assert.Empty(await RowsAsync(orders, "order_id", "customer"));
    }

    [Fact]
    public async Task PreviewInsideTheBatchIsRefusedAndTheBatchGoesOn()
    {
        var orders = await CreateOrdersAsync();

        await using (var batch = await Controller.BeginBatchAsync())
        {
            await batch.ExecuteAsync(Insert(orders, [1L, "Ada"]));
            await Assert.ThrowsAsync<InvalidOperationException>(
                () => batch.QueryAsync(new PreviewBatchQuery([Insert(orders, [2L, "Grace"])])));
            await batch.CommitAsync();
        }

        Assert.Single(await RowsAsync(orders, "order_id", "customer"));
    }

    [Fact]
    public async Task PagingInsideTheBatchCountsItsRows()
    {
        var orders = await CreateOrdersAsync();

        await using var batch = await Controller.BeginBatchAsync();
        await batch.ExecuteAsync(Insert(orders, [1L, "Ada"], [2L, "Grace"], [3L, "Edsger"]));

        var page = await batch.QueryAsync(new GetRowsQuery(orders, limit: 2, offset: 2) { Columns = OrderColumns });
        Assert.Equal(3, page.TotalRowCount);
        Assert.Equal(new object?[] { 3L, "Edsger" }, Assert.Single(page.Rows).ToArray());

        var beyond = await batch.QueryAsync(new GetRowsQuery(orders, limit: 2, offset: 5) { Columns = OrderColumns });
        Assert.Equal(3, beyond.TotalRowCount);
        Assert.Empty(beyond.Rows);
    }

    [Fact]
    public async Task OpenBatchDoesNotHoldUpWorkOnOtherTables()
    {
        var target = await CreateOrdersAsync();
        var otherTarget = await CreateOrdersAsync();
        var other = await CreateOrdersAsync();
        SqlForeignKey ForeignKeyTo(SqlObjectName table) => new()
        {
            Name = Unique("fk"),
            Columns = [new("order_id")],
            ReferencedTable = table,
            ReferencedColumns = [new("order_id")],
        };
        SqlIndex Index() => new() { Name = Unique("ix"), KeyColumns = [new SqlSort(new("amount"))] };

        // The batch creates a table with an index and a foreign key, and a view over it, and
        // leaves them uncommitted.
        await using var batch = await Controller.BeginBatchAsync();
        var mine = new SqlObjectName("warehouse", Unique("orders"));
        await batch.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = mine,
            Columns = OrdersTable(mine).Columns,
            KeyColumns = [new("order_id")],
            Indexes = [Index()],
            ForeignKeys = [ForeignKeyTo(target)],
        }));
        await batch.ExecuteAsync(new CreateOrReplaceViewCommand(new SqlView
        {
            Name = new SqlObjectName("transform", Unique("v_orders")),
            Definition = $"SELECT order_id, customer FROM {mine.Schema}.{mine.Name}",
        }));

        // Reading and changing a table the batch has not touched goes ahead without waiting.
        // Dropping and changing columns looks for the views that read them, which must not
        // wait for the view the batch is making.
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        Assert.NotNull(await Controller.QueryAsync(new GetTableQuery(other), cancellationToken: timeout.Token));
        await Controller.ExecuteAsync(new CreateIndexCommand(other, Index()), cancellationToken: timeout.Token);
        await Controller.ExecuteAsync(new CreateForeignKeyCommand(other, ForeignKeyTo(otherTarget)), cancellationToken: timeout.Token);
        await Controller.ExecuteAsync(
            new AlterTableCommand(other)
            {
                DropColumns = [new("customer")],
                ChangeColumns =
                [
                    new SqlColumnChange(
                        new("ordered_on"), new SqlColumn { Name = new("ordered_at"), DataKind = SqlDataKind.DateTime }),
                ],
            },
            cancellationToken: timeout.Token);
        var preview = await Controller.QueryAsync(
            new PreviewBatchQuery([new CreateIndexCommand(other, Index())]), cancellationToken: timeout.Token);
        Assert.True(preview.WouldSucceed, preview.Failure?.Reason);
        Assert.Empty(
            await Controller.QueryAsync(new GetReferencingForeignKeysQuery(other), cancellationToken: timeout.Token));

        await batch.CommitAsync();
        Assert.True(await Controller.QueryAsync(new ObjectExistsQuery(mine, SqlObjectKind.Table)));
    }

    // The time a batch gives a statement

    /// <summary>A procedure that does nothing for a number of seconds.</summary>
    private async Task<SqlObjectName> CreateWaitAsync(int seconds)
    {
        var procedure = new SqlObjectName("transform", Unique("up_wait"));
        await Controller.ExecuteAsync(new CreateOrReplaceProcedureCommand(
            new SqlProcedure { Name = procedure, Definition = Engine.WaitSql(seconds) }));
        return procedure;
    }

    /// <summary>A procedure that adds an order to a table and then does nothing for a number of seconds.</summary>
    private async Task<SqlObjectName> CreateAddThenWaitAsync(SqlObjectName orders, int seconds)
    {
        var procedure = new SqlObjectName("transform", Unique("up_wait"));
        await Controller.ExecuteAsync(new CreateOrReplaceProcedureCommand(new SqlProcedure
        {
            Name = procedure,
            Definition =
                $"INSERT INTO {orders.Schema}.{orders.Name} (order_id, customer) VALUES (1, 'Ada');\n" +
                Engine.WaitSql(seconds),
        }));
        return procedure;
    }

    // The batch runs one command and no other. The time it gives holds for every statement
    // of it, and on a server that has just started an ordinary statement can take longer
    // than a second too. With one command, the outcome is the same whichever statement the
    // time runs out on.
    [Fact]
    public async Task AStatementThatTakesLongerThanTheBatchGivesItFailsAndTheBatchIsUndone()
    {
        var orders = await CreateOrdersAsync();
        var addThenWait = await CreateAddThenWaitAsync(orders, 20);

        await using var batch = await Controller.BeginBatchAsync(statementTimeout: TimeSpan.FromSeconds(1));
        var started = DateTime.UtcNow;
        var late = await Assert.ThrowsAsync<TimeoutException>(
            () => batch.ExecuteAsync(new ExecuteProcedureCommand(addThenWait)));

        Assert.Equal("A statement ran longer than the 1 second it was given.", late.Message);
        Assert.IsAssignableFrom<DbException>(late.InnerException);
        Assert.InRange(DateTime.UtcNow - started, TimeSpan.FromMilliseconds(500), TimeSpan.FromSeconds(15));
        await Assert.ThrowsAsync<InvalidOperationException>(() => batch.ExecuteAsync(Insert(orders, [2L, "Grace"])));
        Assert.Empty(await RowsAsync(orders, "order_id"));
    }

    [Fact]
    public async Task ABatchThatGivesAStatementEnoughTimeRunsIt()
    {
        var orders = await CreateOrdersAsync();
        var wait = await CreateWaitAsync(2);

        await using (var batch = await Controller.BeginBatchAsync(statementTimeout: TimeSpan.FromSeconds(20)))
        {
            await batch.ExecuteAsync(new ExecuteProcedureCommand(wait));
            await batch.ExecuteAsync(Insert(orders, [1L, "Ada"]));
            await batch.CommitAsync();
        }

        Assert.Single(await RowsAsync(orders, "order_id"));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public async Task ABatchCannotGiveAStatementNoTime(int seconds)
    {
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => Controller.BeginBatchAsync(statementTimeout: TimeSpan.FromSeconds(seconds)));
    }

    [Fact]
    public async Task AStatementThatIsCancelledStopsAndTheBatchIsUndone()
    {
        var orders = await CreateOrdersAsync();
        var wait = await CreateWaitAsync(20);
        using var cancel = new CancellationTokenSource();

        await using var batch = await Controller.BeginBatchAsync(statementTimeout: TimeSpan.FromSeconds(30));
        await batch.ExecuteAsync(Insert(orders, [1L, "Ada"]));
        var started = DateTime.UtcNow;
        cancel.CancelAfter(TimeSpan.FromMilliseconds(500));
        await Assert.ThrowsAnyAsync<Exception>(() => batch.ExecuteAsync(new ExecuteProcedureCommand(wait), cancel.Token));

        Assert.InRange(DateTime.UtcNow - started, TimeSpan.FromMilliseconds(300), TimeSpan.FromSeconds(15));
        Assert.Empty(await RowsAsync(orders, "order_id"));
    }
}
