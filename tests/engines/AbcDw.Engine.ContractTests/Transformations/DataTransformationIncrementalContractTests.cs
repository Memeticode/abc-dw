using Xunit;

namespace AbcDw.Engine.ContractTests;

/// <summary>
/// Incremental SQL: a transformation whose SQL holds tags, the two queries that come of it,
/// the view and the procedure its incremental query has in the database, and what registering,
/// changing, removing, and comparing make of them.
/// </summary>
public abstract class DataTransformationIncrementalContractTests(SqlEngineFixture engine) : RefreshContractTests(engine)
{
    private static SqlObjectName IncrementalViewOf(DataTransformation transformation) =>
        DataTransformationInternalDefinition.IncrementalViewOf(transformation.Id);

    private static SqlObjectName UpsertProcedureOf(DataTransformation transformation) =>
        DataTransformationInternalDefinition.UpsertProcedureOf(transformation.Id);

    /// <summary>Whether the view of a transformation's incremental query and the procedure that reads it are there.</summary>
    private async Task<bool[]> IncrementalObjectsExistAsync(DataTransformation transformation) =>
    [
        await Controller.QueryAsync(new ObjectExistsQuery(IncrementalViewOf(transformation), SqlObjectKind.View)),
        await Controller.QueryAsync(new ObjectExistsQuery(UpsertProcedureOf(transformation), SqlObjectKind.Procedure)),
    ];

    private static readonly bool[] Both = [true, true];

    private static readonly bool[] Neither = [false, false];

    /// <summary>
    /// The piece that keeps a query of orders to the newest order its table holds and the ones
    /// after it. A table without rows holds none, so every order is new to it.
    /// </summary>
    private string FromTheNewestOn(string id, string column = "order_id") =>
        $"WHERE order_id >= (SELECT COALESCE(MAX(held.{column}), 0) " +
        $"FROM {Dialect.Quote(DataTransformationInternalDefinition.OutputTableOf(id))} held)";

    /// <summary>The sales, with a tag at the end of their SQL and the piece that stands there.</summary>
    private DataTransformation IncrementalSales(Orders orders, string? id = null)
    {
        var plain = Sales(orders, id);
        return new DataTransformation
        {
            Id = plain.Id,
            InputSql = $"{plain.InputSql} {{incremental}}",
            IncrementalFragments = [new("", FromTheNewestOn(plain.Id))],
            Columns = plain.Columns,
            MergeKeyColumns = plain.MergeKeyColumns,
        };
    }

    private async Task<(Orders Orders, DataTransformation Sales)> RegisterIncrementalSalesAsync()
    {
        var orders = await CreateOrdersAsync();
        var sales = IncrementalSales(orders);
        await Transformations.RegisterAsync(sales);
        return (orders, sales);
    }

    /// <summary>A definition as it is to be after a change: the same but for its SQL and its pieces.</summary>
    private static DataTransformation With(
        DataTransformation transformation, string sql, params DataTransformationIncrementalFragment[] fragments) => new()
    {
        Id = transformation.Id,
        InputSql = sql,
        IncrementalFragments = fragments,
        Columns = transformation.Columns,
        MergeKeyColumns = transformation.MergeKeyColumns,
        IdentityColumn = transformation.IdentityColumn,
    };

    /// <summary>Runs the procedure of a transformation's incremental query, and says what it did.</summary>
    private async Task<SqlLoadCounts?> UpsertAsync(DataTransformation transformation)
    {
        await using var batch = await Controller.BeginBatchAsync();
        await batch.ExecuteAsync(new ExecuteProcedureCommand(UpsertProcedureOf(transformation)));
        var counts = await batch.QueryAsync(new GetLoadCountsQuery());
        await batch.CommitAsync();
        return counts;
    }

    private async Task<string[]> DescribeAsync(BatchCommand plan)
    {
        var preview = await Controller.QueryAsync(new PreviewBatchQuery(plan.Commands));
        Assert.True(preview.WouldSucceed, preview.Failure?.Reason);
        return preview.Steps.Select(step => step.Description).ToArray();
    }

    private async Task<long> RowCountAsync(DataTransformation transformation) =>
        (await Controller.QueryAsync(new GetRowsQuery(TableOf(transformation), 1))).TotalRowCount;

    // Registering

    [Fact]
    public async Task ATransformationWithIncrementalSqlIsRegisteredWithAViewAndAProcedureForItsIncrementalQuery()
    {
        var orders = await CreateOrdersAsync();
        var sales = IncrementalSales(orders);

        await Transformations.RegisterAsync(sales);

        Assert.Equal(Both, await IncrementalObjectsExistAsync(sales));
        var registered = (await Transformations.GetAsync(sales.Id))!;
        Assert.True(registered.IsIncremental);
        Assert.Equal(sales.InputSql, registered.InputSql);
        Assert.Equal(sales.IncrementalFragments, registered.IncrementalFragments);
        Assert.Equal(sales.IncrementalFragments, (await Transformations.GetRevisionsAsync(sales.Id))[0].IncrementalFragments);

        // Both views return the registered columns, and the table is empty until it is refreshed.
        foreach (var view in new[] { DataTransformationInternalDefinition.InputViewOf(sales.Id), IncrementalViewOf(sales) })
        {
            Assert.Equal(
                ["order_id", "customer", "amount"],
                ColumnNames((await Controller.QueryAsync(new GetViewQuery(view)))!.Columns));
        }

        Assert.Equal(0, await RowCountAsync(sales));
        Assert.Empty(await Transformations.GetProblemsAsync(sales.Id));
    }

    [Fact]
    public async Task TheIncrementalQueryReadsTheTableOfItsTransformationWhichIsNothingItDependsOn()
    {
        var (orders, sales) = await RegisterIncrementalSalesAsync();

        var read = Assert.Single(await Transformations.GetDependenciesAsync(sales.Id));
        var graph = await Transformations.GetGraphAsync();

        Assert.Equal(orders.Dataset, read.Relation);
        Assert.Equal([orders.Dataset], graph.GetUpstream(sales.Id).Select(each => each.Relation));
        Assert.Empty(graph.GetDownstream(sales.Id));
    }

    [Fact]
    public async Task TheViewAndTheProcedureOfTheIncrementalQueryAreMadeOnceTheTableIsThere()
    {
        var orders = await CreateOrdersAsync();
        var sales = IncrementalSales(orders);

        var steps = await DescribeAsync(await Transformations.PlanRegisterAsync(sales));

        var created = Array.IndexOf(steps, $"Run procedure transform.up_create_{sales.Id}");
        Assert.True(created > 0);
        Assert.Equal($"Create or replace view transform.v_increment_{sales.Id}", steps[created + 1]);
        Assert.Equal($"Create or replace procedure transform.up_upsert_{sales.Id}", steps[created + 2]);
        Assert.Contains("Insert 1 row into table transformation_registry.transformation_incremental_fragment", steps);

        // Looking at the plan, and at the incremental query for it, left nothing behind.
        Assert.Equal(Neither, await IncrementalObjectsExistAsync(sales));
        Assert.False(await Controller.QueryAsync(new ObjectExistsQuery(TableOf(sales), SqlObjectKind.Table)));
        Assert.Null(await Transformations.GetAsync(sales.Id));
    }

    [Fact]
    public async Task ATransformationWithoutIncrementalSqlHasNeitherTheViewNorTheProcedure()
    {
        var (_, sales) = await RegisterSalesAsync();

        Assert.Equal(Neither, await IncrementalObjectsExistAsync(sales));
        Assert.False((await Transformations.GetAsync(sales.Id))!.IsIncremental);
        Assert.Empty((await Transformations.GetRevisionsAsync(sales.Id))[0].IncrementalFragments);
    }

    [Fact]
    public async Task ThePiecesAreRecordedInTheOrderOfTheirTagsSoGivingThemInAnotherOrderChangesNothing()
    {
        var orders = await CreateOrdersAsync();
        var plain = Sales(orders);
        var sql = $"{plain.InputSql} WHERE 1 = 1 {{incremental:newest}} {{incremental:priced}}";
        var newest = new DataTransformationIncrementalFragment("newest", $"AND {FromTheNewestOn(plain.Id)[6..]}");
        var priced = new DataTransformationIncrementalFragment("priced", "AND amount IS NOT NULL");

        await Transformations.RegisterAsync(With(plain, sql, priced, newest));
        await Transformations.ChangeAsync(With(plain, sql, newest, priced));

        var registered = (await Transformations.GetAsync(plain.Id))!;
        Assert.Equal([newest, priced], registered.IncrementalFragments);
        Assert.Equal(1, registered.Revision);
        Assert.Single(await Transformations.GetChangesAsync(plain.Id));
        Assert.Empty(await Transformations.GetProblemsAsync(plain.Id));
    }

    // Each of these looks at its incremental query in a transaction of its own, in which its
    // table is created and which is then undone. They must not end up waiting for each other.
    [Fact]
    public async Task SeveralTransformationsWithIncrementalSqlCanBeRegisteredAndComparedAtTheSameTime()
    {
        var orders = await CreateOrdersAsync();
        var registered = Enumerable.Range(0, 4).Select(_ => IncrementalSales(orders)).ToArray();

        await Task.WhenAll(registered.Select(sales => Transformations.RegisterAsync(sales)));
        var problems = await Task.WhenAll(
            registered.Concat(registered).Select(sales => Transformations.GetProblemsAsync(sales.Id)));

        Assert.All(problems, Assert.Empty);
        foreach (var sales in registered)
        {
            Assert.Equal(Both, await IncrementalObjectsExistAsync(sales));
        }
    }

    // What the procedure of the incremental query does

    [Fact]
    public async Task TheProcedureOfTheIncrementalQueryAddsAndChangesRowsAndDeletesNone()
    {
        var (orders, sales) = await RegisterIncrementalSalesAsync();
        Assert.Equal(DataRefreshStatus.Succeeded, (await Refreshes.RefreshAsync(sales.Id)).Status);
        Assert.Equal(3, (await PublishedAsync(sales)).Length);

        // Order 1 leaves the source, order 2 changes below what the incremental query looks at,
        // order 3, the newest the table holds, changes, and order 4 is new.
        await RemoveOrderAsync(orders, 1);
        await SetAmountAsync(orders, 2, 22m);
        await SetAmountAsync(orders, 3, 33m);
        await AddOrderAsync(orders, 4, "initech", 40m);
        var counts = await UpsertAsync(sales);

        Assert.Equal(new SqlLoadCounts(Read: 2, Added: 1, Changed: 1, Deleted: 0), counts);
        Assert.Equal(
            new object?[][] { [1L, "acme", 10.5m], [2L, "globex", 20m], [3L, "acme", 33m], [4L, "initech", 40m] },
            await PublishedAsync(sales));

        // Run again, it finds the newest order as the table has it, and writes nothing.
        Assert.Equal(new SqlLoadCounts(Read: 1, Added: 0, Changed: 0, Deleted: 0), await UpsertAsync(sales));

        // A reload reads the full query: the order that left is deleted, and the one that changed unseen is changed.
        var run = await Refreshes.RefreshAsync(sales.Id, type: DataRefreshType.Reload);
        Assert.Equal(DataRefreshStatus.Succeeded, run.Status);
        Assert.Equal((3L, 0L, 1L), Counts(run));
        Assert.Equal(1, Deleted(run));
        Assert.Equal(
            new object?[][] { [2L, "globex", 22m], [3L, "acme", 33m], [4L, "initech", 40m] },
            await PublishedAsync(sales));
    }

    [Fact]
    public async Task TheProcedureOfTheIncrementalQueryFillsATableThatHoldsNothingWhenItsPieceLetsEverythingThrough()
    {
        var (_, sales) = await RegisterIncrementalSalesAsync();

        var counts = await UpsertAsync(sales);

        Assert.Equal(new SqlLoadCounts(Read: 3, Added: 3, Changed: 0, Deleted: 0), counts);
        Assert.Equal(3, (await PublishedAsync(sales)).Length);
    }

    [Fact]
    public async Task ARowKeepsItsNumberThroughTheProcedureOfTheIncrementalQuery()
    {
        var orders = await CreateOrdersAsync();
        var plain = IncrementalSales(orders);
        var sales = new DataTransformation
        {
            Id = plain.Id,
            InputSql = plain.InputSql,
            IncrementalFragments = plain.IncrementalFragments,
            Columns = plain.Columns,
            MergeKeyColumns = plain.MergeKeyColumns,
            IdentityColumn = new("sales_key"),
        };
        await Transformations.RegisterAsync(sales);
        await Refreshes.RefreshAsync(sales.Id);
        async Task<Dictionary<long, long>> NumbersAsync() =>
            (await Controller.QueryAsync(new GetRowsQuery(TableOf(sales), GetRowsQuery.MaxLimit)
            {
                Columns = [new("order_id"), new("sales_key")],
            })).Rows.ToDictionary(row => (long)row[0]!, row => (long)row[1]!);
        var before = await NumbersAsync();

        await SetAmountAsync(orders, 3, 33m);
        await AddOrderAsync(orders, 4, "initech", 40m);
        await UpsertAsync(sales);

        var after = await NumbersAsync();
        Assert.Equal(4, after.Count);
        Assert.All(before, each => Assert.Equal(each.Value, after[each.Key]));
        Assert.DoesNotContain(after[4], before.Values);
    }

    // Refreshing incrementally

    /// <summary>Which load the one execution of a run ran, and why it reloaded when its run was asked not to.</summary>
    private static (DataRefreshType?, DataRefreshReloadReason?) LoadOf(DataRefreshRun run) =>
        (ExecutionOf(run).Load, ExecutionOf(run).ReloadReason);

    [Fact]
    public async Task ARunThatIsNotToldIsIncrementalAndReloadsATransformationWithoutIncrementalSql()
    {
        var (orders, sales) = await RegisterSalesAsync();
        await Refreshes.RefreshAsync(sales.Id);
        await RemoveOrderAsync(orders, 1);

        var run = await Refreshes.RefreshAsync(sales.Id);

        Assert.Equal((DataRefreshType.Incremental, DataRefreshStatus.Succeeded), (run.Type, run.Status));
        Assert.Equal((DataRefreshType.Reload, DataRefreshReloadReason.NoIncrementalSql), LoadOf(run));

        // So it is what it was before there were two ways: the row that left is deleted.
        Assert.Equal(1, Deleted(run));
        Assert.Equal(2, (await PublishedAsync(sales)).Length);
    }

    [Fact]
    public async Task AnIncrementalRunReloadsATableThatHoldsNothingAndFromThenOnAddsAndChangesOnly()
    {
        var (orders, sales) = await RegisterIncrementalSalesAsync();

        var first = await Refreshes.RefreshAsync(sales.Id);

        Assert.Equal(DataRefreshType.Incremental, first.Type);
        Assert.Equal((DataRefreshType.Reload, DataRefreshReloadReason.EmptyTable), LoadOf(first));
        Assert.Equal((3L, 3L, 0L), Counts(first));

        // Order 1 leaves the source, order 3, the newest the table holds, changes, and order 4 is new.
        await RemoveOrderAsync(orders, 1);
        await SetAmountAsync(orders, 3, 33m);
        await AddOrderAsync(orders, 4, "initech", 40m);
        var second = await Refreshes.RefreshAsync(sales.Id);

        Assert.Equal((DataRefreshType.Incremental, DataRefreshStatus.Succeeded), (second.Type, second.Status));
        Assert.Equal((DataRefreshType.Incremental, null), LoadOf(second));
        Assert.Equal((2L, 1L, 1L), Counts(second));
        Assert.Equal(0, Deleted(second));
        Assert.Equal((3L, 4L), Table(second));
        Assert.Equal(
            new object?[][] { [1L, "acme", 10.5m], [2L, "globex", 20m], [3L, "acme", 33m], [4L, "initech", 40m] },
            await PublishedAsync(sales));

        // What the table holds is recorded as it is for a reload, and its validations were checked.
        var state = await Refreshes.GetStateAsync(sales.Id);
        Assert.Equal((ExecutionOf(second).Id, 4L, 1), (state.Publication!.ExecutionId, state.Publication.RowCount, state.Publication.Revision));
        Assert.Equal(DataRefreshType.Incremental, state.LatestExecution!.Load);
        Assert.Equal(1, ExecutionOf(second).Validations);

        // A reload that is asked for brings the table to what the full query returns.
        var reload = await Refreshes.RefreshAsync(sales.Id, type: DataRefreshType.Reload);

        Assert.Equal(DataRefreshType.Reload, reload.Type);
        Assert.Equal((DataRefreshType.Reload, null), LoadOf(reload));
        Assert.Equal(1, Deleted(reload));
        Assert.Equal(3, (await PublishedAsync(sales)).Length);
    }

    [Fact]
    public async Task AfterItsDefinitionChangedATransformationIsReloadedOnceAndRefreshedIncrementallyAgain()
    {
        var (orders, sales) = await RegisterIncrementalSalesAsync();
        await Refreshes.RefreshAsync(sales.Id);
        await Transformations.ChangeAsync(With(
            sales,
            sales.InputSql,
            new DataTransformationIncrementalFragment(
                "", $"WHERE order_id > (SELECT COALESCE(MAX(held.order_id), 0) FROM {Published(sales)} held)")));
        await RemoveOrderAsync(orders, 1);

        var afterTheChange = await Refreshes.RefreshAsync(sales.Id);
        await AddOrderAsync(orders, 4, "initech", 40m);
        var next = await Refreshes.RefreshAsync(sales.Id);

        Assert.Equal((DataRefreshType.Reload, DataRefreshReloadReason.DefinitionChanged), LoadOf(afterTheChange));
        Assert.Equal(1, Deleted(afterTheChange));
        Assert.Equal((DataRefreshType.Incremental, null), LoadOf(next));
        Assert.Equal((1L, 1L, 0L), Counts(next));
        Assert.Equal(2, ExecutionOf(next).Revision);
    }

    [Fact]
    public async Task AfterItsTableWasClearedATransformationIsReloaded()
    {
        var (orders, sales) = await RegisterIncrementalSalesAsync();
        await Refreshes.RefreshAsync(sales.Id);

        // The customer comes before the order's ID, which the table cannot take with its rows in it.
        await Transformations.ChangeAsync(
            new DataTransformation
            {
                Id = sales.Id,
                InputSql = $"SELECT customer, order_id, amount FROM {Dialect.Quote(orders.Dataset)} {{incremental}}",
                IncrementalFragments = sales.IncrementalFragments,
                Columns = [sales.Columns[1], sales.Columns[0], sales.Columns[2]],
                MergeKeyColumns = sales.MergeKeyColumns,
            },
            clearTable: true);

        var run = await Refreshes.RefreshAsync(sales.Id);

        Assert.Equal((DataRefreshType.Reload, DataRefreshReloadReason.EmptyTable), LoadOf(run));
        Assert.Equal((0L, 3L), Table(run));
    }

    [Fact]
    public async Task AnIncrementalRunOfSeveralReloadsTheOnesThatCannotBeRefreshedIncrementallyAndSaysSoWhereverItIsRead()
    {
        var orders = await CreateOrdersAsync();
        var plain = Sales(orders);
        var incremental = IncrementalSales(orders);
        await Transformations.RegisterAsync(plain);
        await Transformations.RegisterAsync(incremental);
        await Refreshes.RefreshManyAsync([plain.Id, incremental.Id]);
        await AddOrderAsync(orders, 4, "initech", 40m);

        var run = await Refreshes.RefreshManyAsync([plain.Id, incremental.Id]);

        (DataRefreshType?, DataRefreshReloadReason?) LoadIn(DataRefreshRun read, DataTransformation of) =>
            read.Executions.Single(execution => execution.TransformationId == of.Id) is var execution
                ? (execution.Load, execution.ReloadReason)
                : default;
        var readBack = (await Refreshes.GetRunAsync(run.Id))!;
        var listed = (await Refreshes.ListRunsAsync(GetRowsQuery.MaxLimit)).Items.Single(each => each.Id == run.Id);
        foreach (var read in new[] { run, readBack, listed })
        {
            Assert.Equal(DataRefreshType.Incremental, read.Type);
            Assert.Equal((DataRefreshType.Reload, DataRefreshReloadReason.NoIncrementalSql), LoadIn(read, plain));
            Assert.Equal((DataRefreshType.Incremental, null), LoadIn(read, incremental));
        }

        // The executions of a transformation say it too, the newest first.
        Assert.Equal(
            [(DataRefreshType.Incremental, null), (DataRefreshType.Reload, DataRefreshReloadReason.EmptyTable)],
            (await Refreshes.ListExecutionsAsync(incremental.Id, 10)).Items
                .Select(execution => ((DataRefreshType?)execution.Load, execution.ReloadReason)));
        Assert.Equal(4, (await PublishedAsync(plain)).Length);
        Assert.Equal(4, (await PublishedAsync(incremental)).Length);
    }

    [Fact]
    public async Task AnIncrementalLoadThatIsRefusedLeavesTheTableAsItWasAndSaysWhichLoadItWas()
    {
        var orders = await CreateOrdersAsync();
        await SetAmountAsync(orders, 3, 30m);
        var plain = IncrementalSales(orders);
        var sales = new DataTransformation
        {
            Id = plain.Id,
            InputSql = plain.InputSql,
            IncrementalFragments = plain.IncrementalFragments,
            Columns = [plain.Columns[0], plain.Columns[1], Column("amount", SqlDataKind.Decimal, isNullable: false, precision: 12, scale: 2)],
            MergeKeyColumns = plain.MergeKeyColumns,
        };
        await Transformations.RegisterAsync(sales);
        await Refreshes.RefreshAsync(sales.Id);

        // An order without an amount, which the table requires.
        await AddOrderAsync(orders, 4, "initech", null);
        var run = await Refreshes.RefreshAsync(sales.Id);

        Assert.Equal(DataRefreshStatus.Failed, run.Status);
        Assert.Equal((DataRefreshType.Incremental, null), LoadOf(run));
        Assert.StartsWith("Its input was refused. 1 row of ", ExecutionOf(run).Reason);
        Assert.Contains(Label(IncrementalViewOf(sales)), ExecutionOf(run).Reason);
        Assert.Equal(3, (await PublishedAsync(sales)).Length);
        Assert.Equal((3L, null), Table(run));
    }

    // What a run was asked, and which load an execution ran, are kept apart from the run and
    // the execution, which were there first.
    [Fact]
    public async Task ARunFromBeforeTheTwoWereToldApartIsReadAsAReloadWhoseExecutionsDoNotSayWhichLoadTheyRan()
    {
        var (_, sales) = await RegisterSalesAsync();
        var run = await Refreshes.RefreshAsync(sales.Id);
        var registry = "transformation_registry";
        await Controller.ExecuteAsync(new DeleteRowsCommand(new SqlObjectName(registry, "refresh_run_type"))
        {
            Filters = [new SqlFilter(new("run_id"), SqlFilterOperator.Equal, run.Id)],
        });
        await Controller.ExecuteAsync(new DeleteRowsCommand(new SqlObjectName(registry, "refresh_execution_load"))
        {
            Filters = [new SqlFilter(new("run_id"), SqlFilterOperator.Equal, run.Id)],
        });

        var read = (await Refreshes.GetRunAsync(run.Id))!;

        Assert.Equal(DataRefreshType.Reload, read.Type);
        Assert.Equal((null, null), LoadOf(read));
        Assert.Equal(DataRefreshCoverage.Single, read.Coverage);
    }

    // Looking at the rows of an incremental query

    [Fact]
    public async Task TheRowsOfAnIncrementalQueryAreWhatAnIncrementalRefreshWouldAddOrChangeNow()
    {
        var (orders, sales) = await RegisterIncrementalSalesAsync();
        await Refreshes.RefreshAsync(sales.Id);
        await AddOrderAsync(orders, 4, "initech", 40m);

        // The newest order the table holds and the one after it, of the four the full query returns.
        var rows = await Transformations.PreviewIncrementalRowsAsync(sales.Id, sales.InputSql, sales.IncrementalFragments, 10);
        var full = await Transformations.PreviewRowsAsync(sales.InputSql, 10);

        Assert.Equal(["order_id", "customer", "amount"], ColumnNames(rows.Columns));
        Assert.Equal(2, rows.TotalRowCount);
        Assert.Equal(4, full.TotalRowCount);

        // Another piece is run as it is given, without being registered, and nothing is kept of it.
        var none = await Transformations.PreviewIncrementalRowsAsync(
            sales.Id, sales.InputSql, [new DataTransformationIncrementalFragment("", "WHERE order_id > 100")], 10);
        Assert.Equal(0, none.TotalRowCount);
        Assert.Equal(1, (await Transformations.GetAsync(sales.Id))!.Revision);
        Assert.Equal(3, await RowCountAsync(sales));
    }

    [Fact]
    public async Task TheRowsOfAnIncrementalQueryAreNotReadForWhatIsNotRegisteredOrReadsWhatItMayNot()
    {
        var orders = await CreateOrdersAsync();
        var unregistered = IncrementalSales(orders);
        var (_, sales) = await RegisterIncrementalSalesAsync();

        var early = await Assert.ThrowsAsync<InvalidOperationException>(() => Transformations.PreviewIncrementalRowsAsync(
            unregistered.Id, unregistered.InputSql, unregistered.IncrementalFragments, 10));
        var unmanaged = await Assert.ThrowsAsync<InvalidOperationException>(() => Transformations.PreviewIncrementalRowsAsync(
            sales.Id,
            sales.InputSql,
            [new DataTransformationIncrementalFragment("", $"WHERE order_id IN (SELECT order_id FROM {Dialect.Quote(orders.Table)})")],
            10));
        var untold = await Assert.ThrowsAsync<ArgumentException>(
            () => Transformations.PreviewIncrementalRowsAsync(sales.Id, sales.InputSql, [], 10));

        Assert.Equal(
            $"The incremental query of transformation '{unregistered.Id}' reads against the table of the transformation, " +
            "which is there once the transformation is registered. Its rows can be looked at then.",
            early.Message);
        Assert.StartsWith($"The incremental query reads {Label(orders.Table)}, which is not a registered dataset", unmanaged.Message);
        Assert.StartsWith($"The SQL of transformation '{sales.Id}' has the tag {{incremental}}, ", untold.Message);
    }

    // What is refused

    [Fact]
    public async Task AnIncrementalQueryTheDatabaseCannotReadIsRefusedAndNothingIsRegistered()
    {
        var orders = await CreateOrdersAsync();
        var sales = With(Sales(orders), $"{SalesSql(orders)} {{incremental}}", new DataTransformationIncrementalFragment("", "WHERE no_such_column > 1"));

        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(() => Transformations.RegisterAsync(sales));

        Assert.StartsWith(
            $"The incremental query of transformation '{sales.Id}' cannot be used. The query is not valid: ", refusal.Message);
        Assert.Contains("no_such_column", refusal.Message);

        // The place of the fault would be one in a text nobody wrote as it stands.
        Assert.IsNotType<SqlStatementException>(refusal);
        Assert.Null(await Transformations.GetAsync(sales.Id));
        Assert.Equal(Neither, await IncrementalObjectsExistAsync(sales));
        Assert.False(await Controller.QueryAsync(new ObjectExistsQuery(TableOf(sales), SqlObjectKind.Table)));
    }

    [Fact]
    public async Task APieceThatHoldsAStatementOfItsOwnIsRefusedAndNoneOfItIsRun()
    {
        var orders = await CreateOrdersAsync();
        var victim = new SqlObjectName(orders.Table.Schema, "victim");
        await Controller.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = victim,
            Columns = [Column("id", SqlDataKind.Int32, isNullable: false)],
            KeyColumns = [new("id")],
        }));
        var sales = With(
            Sales(orders),
            $"{SalesSql(orders)} {{incremental}}",
            new DataTransformationIncrementalFragment("", $"WHERE order_id > 1; DROP TABLE {Dialect.Quote(victim)}"));

        await Assert.ThrowsAnyAsync<InvalidOperationException>(() => Transformations.RegisterAsync(sales));

        Assert.True(await Controller.QueryAsync(new ObjectExistsQuery(victim, SqlObjectKind.Table)));
        Assert.Null(await Transformations.GetAsync(sales.Id));
    }

    [Fact]
    public async Task AnIncrementalQueryMayReadNothingButWhatAnInputMayAndItsOwnTable()
    {
        var orders = await CreateOrdersAsync();
        var sales = With(
            Sales(orders),
            $"{SalesSql(orders)} {{incremental}}",
            new DataTransformationIncrementalFragment(
                "", $"WHERE order_id > (SELECT COALESCE(MAX(order_id), 0) FROM {Dialect.Quote(orders.Table)})"));

        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(() => Transformations.RegisterAsync(sales));

        Assert.Equal(
            $"The incremental query reads {Label(orders.Table)}, which is not a registered dataset, a reference, or the " +
            "table of a transformation. An incremental query can read nothing else.",
            refusal.Message);
        Assert.Null(await Transformations.GetAsync(sales.Id));
    }

    [Fact]
    public async Task TheFullQueryMayNotReadTheTableOfItsOwnTransformation()
    {
        var (orders, sales) = await RegisterIncrementalSalesAsync();

        // The piece that reads the table, written into the SQL itself.
        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Transformations.ChangeAsync(With(sales, $"{SalesSql(orders)} {sales.IncrementalFragments[0].Sql}")));

        Assert.StartsWith(
            $"Transformation '{sales.Id}' cannot be changed because transformations would then read each other in a circle",
            refusal.Message);
        Assert.Equal(1, (await Transformations.GetAsync(sales.Id))!.Revision);
    }

    [Fact]
    public async Task AnIncrementalQueryThatReturnsOtherColumnsThanTheFullQueryIsRefused()
    {
        var orders = await CreateOrdersAsync();
        var dataset = Dialect.Quote(orders.Dataset);
        var more = With(
            Sales(orders),
            $"SELECT order_id, customer, amount {{incremental}} FROM {dataset}",
            new DataTransformationIncrementalFragment("", ", ordered_on"));
        var other = With(
            Sales(orders),
            $"SELECT order_id, customer, amount FROM {dataset} {{incremental}}",
            new DataTransformationIncrementalFragment(
                "", $"WHERE order_id > 1 UNION ALL SELECT order_id, customer, CAST(order_id AS float) FROM {dataset}"));

        var counted = await Assert.ThrowsAsync<ArgumentException>(() => Transformations.RegisterAsync(more));
        var kinds = await Assert.ThrowsAsync<ArgumentException>(() => Transformations.RegisterAsync(other));

        Assert.Equal(
            $"The incremental query of transformation '{more.Id}' must return the columns its SQL returns without the " +
            "incremental SQL, in the same order: order_id, customer, amount. It returns order_id, customer, amount, ordered_on.",
            counted.Message);
        Assert.Equal(
            $"Column 'amount' of transformation '{other.Id}' holds Float64 values in its incremental query, and " +
            "Decimal values without the incremental SQL.",
            kinds.Message);
        Assert.Null(await Transformations.GetAsync(more.Id));
        Assert.Null(await Transformations.GetAsync(other.Id));
    }

    [Fact]
    public async Task ATagWithoutItsPieceAndAPieceWithoutItsTagAreRefusedBeforeTheDatabaseIsAsked()
    {
        var orders = await CreateOrdersAsync();
        var untold = With(Sales(orders), $"{SalesSql(orders)} {{incremental}}");
        var unplaced = With(Sales(orders), SalesSql(orders), new DataTransformationIncrementalFragment("", "WHERE order_id > 1"));

        var tag = await Assert.ThrowsAsync<ArgumentException>(() => Transformations.RegisterAsync(untold));
        var piece = await Assert.ThrowsAsync<ArgumentException>(() => Transformations.PlanRegisterAsync(unplaced));

        Assert.StartsWith($"The SQL of transformation '{untold.Id}' has the tag {{incremental}}, ", tag.Message);
        Assert.StartsWith($"Transformation '{unplaced.Id}' has incremental SQL for the tag {{incremental}}, ", piece.Message);
    }

    // What a piece reads besides

    [Fact]
    public async Task WhatAPieceReadsOfAnotherTransformationIsSomethingItsTransformationDependsOn()
    {
        var (orders, sales) = await RegisterSalesAsync();
        var plain = Sales(orders, Unique("recent"));
        var recent = With(
            plain,
            $"{plain.InputSql} {{incremental}}",
            new DataTransformationIncrementalFragment("", $"WHERE customer IN (SELECT customer FROM {Published(sales)})"));

        await Transformations.RegisterAsync(recent);

        Assert.Equal(
            [
                (DataTransformationDependencyKind.SourceDataset, orders.Dataset),
                (DataTransformationDependencyKind.Transformation, TableOf(sales)),
            ],
            (await Transformations.GetDependenciesAsync(recent.Id)).Select(read => (read.Kind, read.Relation)));
        var graph = await Transformations.GetGraphAsync();
        Assert.Equal([recent.Id], graph.GetDownstream(sales.Id));
        Assert.Empty(await Transformations.GetProblemsAsync(recent.Id));

        // So the one it reads cannot be removed, and cannot come to read it in turn.
        var removal = await Assert.ThrowsAsync<InvalidOperationException>(() => Transformations.RemoveAsync(sales.Id));
        var circle = await Assert.ThrowsAsync<InvalidOperationException>(() => Transformations.ChangeAsync(
            Changed(sales, sql: $"SELECT order_id, customer, CAST(NULL AS decimal(12, 2)) AS amount FROM {Published(recent)}")));

        Assert.Equal(
            $"Transformation '{sales.Id}' cannot be removed because transformation '{recent.Id}' reads its table, " +
            $"{Label(TableOf(sales))}.",
            removal.Message);
        Assert.StartsWith(
            $"Transformation '{sales.Id}' cannot be changed because transformations would then read each other in a circle",
            circle.Message);
    }

    // Changing

    [Fact]
    public async Task ATransformationIsGivenIncrementalSqlAndTheColumnItsPieceReadsInOneChange()
    {
        var (orders, sales) = await RegisterSalesAsync();
        await Refreshes.RefreshAsync(sales.Id);
        var changed = new DataTransformation
        {
            Id = sales.Id,
            InputSql = $"SELECT order_id, customer, amount, ordered_on FROM {Dialect.Quote(orders.Dataset)} {{incremental}}",
            IncrementalFragments = [new("", $"WHERE ordered_on >= (SELECT MAX(ordered_on) FROM {Published(sales)})")],
            Columns = [.. sales.Columns, Column("ordered_on", SqlDataKind.Date)],
            MergeKeyColumns = sales.MergeKeyColumns,
        };

        // The table has no such column yet, and the incremental query is looked at as though it had.
        var steps = await DescribeAsync(await Transformations.PlanChangeAsync(changed));
        Assert.Equal(Neither, await IncrementalObjectsExistAsync(sales));
        await Transformations.ChangeAsync(changed);

        Assert.Contains($"Create or replace view transform.v_increment_{sales.Id}", steps);
        Assert.Contains($"Create or replace procedure transform.up_upsert_{sales.Id}", steps);
        Assert.Equal(Both, await IncrementalObjectsExistAsync(sales));
        var registered = (await Transformations.GetAsync(sales.Id))!;
        Assert.Equal(2, registered.Revision);
        Assert.Equal(changed.IncrementalFragments, registered.IncrementalFragments);
        Assert.Equal(3, await RowCountAsync(sales));
        Assert.Empty(await Transformations.GetProblemsAsync(sales.Id));

        // Each revision has the incremental SQL it had.
        var revisions = await Transformations.GetRevisionsAsync(sales.Id);
        Assert.Equal(changed.IncrementalFragments, revisions[0].IncrementalFragments);
        Assert.Empty(revisions[1].IncrementalFragments);
    }

    // Looking at an incremental query that reads a column the table is yet to have gives the
    // table that column for a moment, which a refresh that loads the table would be in the way of.
    [Fact]
    public async Task WhileARefreshRunsAnIncrementalQueryIsNotLookedAtWithATableThatIsYetToChange()
    {
        var (orders, sales) = await RegisterIncrementalSalesAsync();
        var widened = new DataTransformation
        {
            Id = sales.Id,
            InputSql = $"SELECT order_id, customer, amount, ordered_on FROM {Dialect.Quote(orders.Dataset)} {{incremental}}",
            IncrementalFragments = [new("", $"WHERE ordered_on >= (SELECT MAX(held.ordered_on) FROM {Published(sales)} held)")],
            Columns = [.. sales.Columns, Column("ordered_on", SqlDataKind.Date)],
            MergeKeyColumns = sales.MergeKeyColumns,
        };
        var reworded = With(sales, sales.InputSql, new DataTransformationIncrementalFragment("", FromTheNewestOn(sales.Id) + " AND 1 = 1"));

        await using (var held = await Controller.TryLockAsync("abcdw_refresh"))
        {
            Assert.NotNull(held);

            var refusal = await Assert.ThrowsAsync<InvalidOperationException>(() => Transformations.PlanChangeAsync(widened));
            Assert.Equal(
                "A refresh is running. No transformation can be registered, changed, or removed until it has ended.",
                refusal.Message);

            // A change that leaves the table as it is can be planned as before, and is refused when it is made.
            await Transformations.PlanChangeAsync(reworded);
            await Assert.ThrowsAsync<SqlBatchException>(() => Transformations.ChangeAsync(reworded));
        }

        await Transformations.ChangeAsync(widened);

        Assert.Equal(2, (await Transformations.GetAsync(sales.Id))!.Revision);
        Assert.Empty(await Transformations.GetProblemsAsync(sales.Id));
    }

    [Fact]
    public async Task AnotherPieceAloneMakesARevisionAndTheViewOfTheIncrementalQueryAgain()
    {
        var (orders, sales) = await RegisterIncrementalSalesAsync();
        var before = (await Controller.QueryAsync(new GetViewQuery(IncrementalViewOf(sales))))!.Definition;
        var changed = With(
            sales,
            sales.InputSql,
            new DataTransformationIncrementalFragment(
                "", $"WHERE order_id > (SELECT COALESCE(MAX(order_id), 0) FROM {Published(sales)})"));

        await Transformations.ChangeAsync(changed);
        await Transformations.ChangeAsync(changed);

        var registered = (await Transformations.GetAsync(sales.Id))!;
        Assert.Equal(2, registered.Revision);
        Assert.Equal(changed.IncrementalFragments, registered.IncrementalFragments);
        Assert.Equal(2, (await Transformations.GetChangesAsync(sales.Id)).Count);
        Assert.NotEqual(before, (await Controller.QueryAsync(new GetViewQuery(IncrementalViewOf(sales))))!.Definition);
        Assert.Empty(await Transformations.GetProblemsAsync(sales.Id));

        // The procedure reads the view as it is now: the newest order the table holds is no longer read again.
        await UpsertAsync(sales);
        await AddOrderAsync(orders, 4, "initech", 40m);
        Assert.Equal(new SqlLoadCounts(Read: 1, Added: 1, Changed: 0, Deleted: 0), await UpsertAsync(sales));
    }

    [Fact]
    public async Task TakingTheIncrementalSqlAwayDropsTheViewAndTheProcedureOfTheIncrementalQuery()
    {
        var (orders, sales) = await RegisterIncrementalSalesAsync();
        await Refreshes.RefreshAsync(sales.Id);

        // Leaving the pieces out while the tag stands is refused, which is what a caller that knows of neither does.
        var halfway = await Assert.ThrowsAsync<ArgumentException>(() => Transformations.ChangeAsync(With(sales, sales.InputSql)));
        Assert.Equal(Both, await IncrementalObjectsExistAsync(sales));

        await Transformations.ChangeAsync(With(sales, SalesSql(orders)));

        Assert.StartsWith($"The SQL of transformation '{sales.Id}' has the tag {{incremental}}, ", halfway.Message);
        Assert.Equal(Neither, await IncrementalObjectsExistAsync(sales));
        var registered = (await Transformations.GetAsync(sales.Id))!;
        Assert.Equal((2, false), (registered.Revision, registered.IsIncremental));
        Assert.Equal(3, await RowCountAsync(sales));
        Assert.Empty(await Transformations.GetProblemsAsync(sales.Id));
        Assert.Equal(DataRefreshStatus.Succeeded, (await Refreshes.RefreshAsync(sales.Id)).Status);
    }

    [Fact]
    public async Task AChangeThatClearsTheTableLooksAtTheIncrementalQueryWithTheTableAsItIsToBe()
    {
        var (orders, sales) = await RegisterIncrementalSalesAsync();
        await Refreshes.RefreshAsync(sales.Id);
        var dataset = Dialect.Quote(orders.Dataset);
        DataTransformation Renamed(string watermark) => new()
        {
            Id = sales.Id,
            InputSql = $"SELECT order_id AS id, customer, amount FROM {dataset} {{incremental}}",
            IncrementalFragments = [new("", FromTheNewestOn(sales.Id, watermark))],
            Columns = [Column("id", SqlDataKind.Int64), sales.Columns[1], sales.Columns[2]],
            MergeKeyColumns = [new("id")],
        };

        // The piece still reads the column the change takes away, which the table is not to have.
        var stale = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Transformations.ChangeAsync(Renamed("order_id"), clearTable: true));
        Assert.StartsWith($"The incremental query of transformation '{sales.Id}' cannot be used. ", stale.Message);
        Assert.Equal(3, await RowCountAsync(sales));
        Assert.Empty(await Transformations.GetProblemsAsync(sales.Id));

        // Reading the column the table is to have, it is taken, though the table has no such column yet.
        await Transformations.ChangeAsync(Renamed("id"), clearTable: true);

        var registered = (await Transformations.GetAsync(sales.Id))!;
        Assert.Equal(2, registered.Revision);
        Assert.Equal(["id", "customer", "amount"], ColumnNames(registered.Columns));
        Assert.Equal(Both, await IncrementalObjectsExistAsync(sales));
        Assert.Equal(0, await RowCountAsync(sales));
        Assert.Empty(await Transformations.GetProblemsAsync(sales.Id));
        Assert.Equal(new SqlLoadCounts(Read: 3, Added: 3, Changed: 0, Deleted: 0), await UpsertAsync(sales));
    }

    [Fact]
    public async Task AChangeThatClearsATableMakesTheIncrementalViewsThatReadItAgain()
    {
        var (orders, sales) = await RegisterSalesAsync();
        var plain = Sales(orders, Unique("recent"));
        var recent = With(
            plain,
            $"{plain.InputSql} {{incremental}}",
            new DataTransformationIncrementalFragment("", $"WHERE customer IN (SELECT customer FROM {Published(sales)})"));
        await Transformations.RegisterAsync(recent);
        await Refreshes.RefreshManyAsync([sales.Id, recent.Id]);
        var dataset = Dialect.Quote(orders.Dataset);

        // Without the column the piece of the other reads, the change is refused.
        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(() => Transformations.ChangeAsync(
            new DataTransformation
            {
                Id = sales.Id,
                InputSql = $"SELECT order_id, amount FROM {dataset}",
                Columns = [sales.Columns[0], sales.Columns[2]],
                MergeKeyColumns = sales.MergeKeyColumns,
            },
            clearTable: true));
        Assert.Equal(
            $"Transformation '{sales.Id}' cannot be changed this way, because transformation '{recent.Id}' reads column " +
            "'customer'. Change that first.",
            refusal.Message);

        // With its columns in another order, the table is cleared and the view of the other is there again.
        await Transformations.ChangeAsync(
            new DataTransformation
            {
                Id = sales.Id,
                InputSql = $"SELECT order_id, amount, customer FROM {dataset}",
                Columns = [sales.Columns[0], sales.Columns[2], sales.Columns[1]],
                MergeKeyColumns = sales.MergeKeyColumns,
            },
            clearTable: true);

        Assert.Equal(0, await RowCountAsync(sales));
        Assert.Equal(Both, await IncrementalObjectsExistAsync(recent));
        Assert.Equal(3, await RowCountAsync(recent));
        Assert.Empty(await Transformations.GetProblemsAsync(sales.Id));
        Assert.Empty(await Transformations.GetProblemsAsync(recent.Id));
    }

    // Removing

    [Fact]
    public async Task RemovingDropsTheViewAndTheProcedureOfTheIncrementalQueryBeforeTheTable()
    {
        var (_, sales) = await RegisterIncrementalSalesAsync();
        await Refreshes.RefreshAsync(sales.Id);

        var steps = await DescribeAsync(await Transformations.PlanRemoveAsync(sales.Id));
        await Transformations.RemoveAsync(sales.Id);

        var deleted = Array.IndexOf(steps, $"Run procedure transform.up_delete_{sales.Id}");
        Assert.Equal($"Drop procedure transform.up_upsert_{sales.Id} if it exists", steps[deleted - 2]);
        Assert.Equal($"Drop view transform.v_increment_{sales.Id} if it exists", steps[deleted - 1]);
        Assert.Equal(Neither, await IncrementalObjectsExistAsync(sales));
        Assert.False(await Controller.QueryAsync(new ObjectExistsQuery(TableOf(sales), SqlObjectKind.Table)));
        Assert.Null(await Transformations.GetAsync(sales.Id));

        // Nothing of it is left that would be in the way of registering it again.
        await Transformations.RegisterAsync(sales);
        Assert.Empty(await Transformations.GetProblemsAsync(sales.Id));
    }

    // Comparing with the database

    [Fact]
    public async Task AViewOfTheIncrementalQueryThatIsGoneOrChangedIsReported()
    {
        var (orders, sales) = await RegisterIncrementalSalesAsync();
        var view = IncrementalViewOf(sales);

        await Controller.ExecuteAsync(new CreateOrReplaceViewCommand(new SqlView
        {
            Name = view,
            Definition = $"{SalesSql(orders)} WHERE order_id > 100",
            Owner = AbcDwRoles.Engineer,
        }));
        var changed = await Transformations.GetProblemsAsync(sales.Id);
        await Controller.ExecuteAsync(new DropObjectCommand(view, SqlObjectKind.View));
        var gone = await Transformations.GetProblemsAsync(sales.Id);

        Assert.Equal(
            [$"Its incremental view, {Label(view)}, is not the view its incremental query defines. It was changed outside AbcDw."],
            changed);
        Assert.Equal([$"Its incremental view, {Label(view)}, is missing."], gone);

        // So it is not refreshed until it agrees again, which taking its incremental SQL away and giving it again brings about.
        Assert.Equal(DataRefreshStatus.Failed, (await Refreshes.RefreshAsync(sales.Id)).Status);
        await Transformations.ChangeAsync(With(sales, SalesSql(orders)));
        await Transformations.ChangeAsync(sales);
        Assert.Empty(await Transformations.GetProblemsAsync(sales.Id));
    }

    [Fact]
    public async Task AProcedureOfTheIncrementalQueryThatIsGoneIsReportedAndMadeAgainBySettingUp()
    {
        var (_, sales) = await RegisterIncrementalSalesAsync();
        var procedure = UpsertProcedureOf(sales);
        var database = new AbcDwDatabase(Controller);
        Assert.DoesNotContain(procedure, (await database.GetStateAsync()).OutdatedProcedures);

        await Controller.ExecuteAsync(new DropObjectCommand(procedure, SqlObjectKind.Procedure));

        Assert.Equal(
            [
                $"The procedure that adds and changes the rows of its incremental query, {Label(procedure)}, is missing. " +
                "Setting up the database on the Administration page makes it again.",
            ],
            await Transformations.GetProblemsAsync(sales.Id));
        Assert.Contains(procedure, (await database.GetStateAsync()).OutdatedProcedures);

        await database.SetUpAsync();

        Assert.Empty(await Transformations.GetProblemsAsync(sales.Id));
        Assert.Equal(new SqlLoadCounts(Read: 3, Added: 3, Changed: 0, Deleted: 0), await UpsertAsync(sales));
    }

    // Looking at SQL that holds tags

    [Fact]
    public async Task SqlThatHoldsTagsIsLookedAtAsItsFullQueryAndAFaultIsWhereItIsInTheSql()
    {
        var orders = await CreateOrdersAsync();
        var dataset = Dialect.Quote(orders.Dataset);
        var sql = $"{SalesSql(orders)} {{incremental}}";
        var faulty = $"SELECT order_id {{incremental:more}},\n  no_such_column\nFROM {dataset}";

        var inspection = await Transformations.InspectAsync(sql);
        var rows = await Transformations.PreviewRowsAsync(sql, 10);
        var fault = await Assert.ThrowsAsync<SqlStatementException>(() => Transformations.InspectAsync(faulty));
        var unreadable = await Assert.ThrowsAsync<ArgumentException>(
            () => Transformations.InspectAsync($"SELECT order_id FROM {dataset} {{incremental[more]}}"));

        Assert.Equal(["order_id", "customer", "amount"], ColumnNames(inspection.Columns));
        Assert.Equal(orders.Dataset, Assert.Single(inspection.Dependencies).Relation);
        Assert.Equal(3, rows.TotalRowCount);
        Assert.Equal("no_such_column", faulty.Substring(fault.Position!.Value, fault.Length!.Value));
        Assert.StartsWith("'{incremental[more]}' is not a tag that can be read. ", unreadable.Message);
    }
}
