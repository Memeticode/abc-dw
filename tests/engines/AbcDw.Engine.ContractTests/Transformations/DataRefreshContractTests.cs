using Xunit;

namespace AbcDw.Engine.ContractTests;

/// <summary>
/// Refreshing one transformation: what is published, what is recorded, and that a refresh
/// that does not succeed leaves the table and the record of what it holds as they were.
/// </summary>
public abstract class DataRefreshContractTests(SqlEngineFixture engine) : RefreshContractTests(engine)
{
    // What a refresh publishes and records

    [Fact]
    public async Task TheFirstRefreshPublishesWhatTheInputReturnsAndRecordsIt()
    {
        var (_, sales) = await RegisterSalesAsync();
        var unpublished = await Refreshes.GetStateAsync(sales.Id);
        var before = DateTimeOffset.UtcNow.AddMilliseconds(-1);

        var run = await Refreshes.RefreshAsync(sales.Id, context: new SqlContext { User = "ada", Comment = "First load" });

        // Until it is refreshed, a transformation has nothing published and no execution.
        Assert.Null(unpublished.Publication);
        Assert.Null(unpublished.LatestExecution);

        Assert.Equal(DataRefreshStatus.Succeeded, run.Status);
        Assert.Equal(DataRefreshScope.Selected, run.Scope);
        Assert.Equal(("ada", "First load"), (run.RequestedBy, run.Comment));
        Assert.InRange(run.StartedAt, before, DateTimeOffset.UtcNow);
        Assert.InRange(run.CompletedAt!.Value, run.StartedAt, DateTimeOffset.UtcNow);

        var execution = ExecutionOf(run);
        Assert.Equal(
            (run.Id, sales.Id, 0, true, 1),
            (execution.RunId, execution.TransformationId, execution.Position, execution.Requested, execution.Revision));
        Assert.Equal(DataRefreshStatus.Succeeded, execution.Status);
        Assert.Null(execution.Reason);
        Assert.Equal(run.StartedAt, execution.RunStartedAt);
        Assert.InRange(execution.StartedAt!.Value, run.StartedAt, run.CompletedAt.Value);
        Assert.InRange(execution.CompletedAt!.Value, execution.StartedAt.Value, run.CompletedAt.Value);
        Assert.Equal((3L, 3L, 0L), Counts(run));
        Assert.Equal(0, Deleted(run));

        // The table was empty before and holds the three rows now.
        Assert.Equal((0L, 3L), Table(run));
        Assert.Equal(DataRefreshCoverage.Single, run.Coverage);

        Assert.Equal(
            new object?[][] { [1L, "acme", 10.5m], [2L, "globex", 20m], [3L, "acme", null] },
            await PublishedAsync(sales));

        var state = await Refreshes.GetStateAsync(sales.Id);
        Assert.Equal(
            new DataTransformationPublication(sales.Id, 1, execution.Id, execution.CompletedAt.Value, RowCount: 3),
            state.Publication);
        Assert.Equal(execution, state.LatestExecution);
    }

    [Fact]
    public async Task ALaterRefreshAddsNewRowsChangesTheOnesThatChangedAndDeletesTheOnesThatLeftTheInput()
    {
        var (orders, sales) = await RegisterSalesAsync();
        var first = await Refreshes.RefreshAsync(sales.Id);

        // Order 1 changes, order 2 leaves the input, order 3 stays as it is, and order 4 is new.
        await SetAmountAsync(orders, 1, 11m);
        await RemoveOrderAsync(orders, 2);
        await AddOrderAsync(orders, 4, "initech", 40m);
        var later = await Refreshes.RefreshAsync(sales.Id);

        Assert.Equal(DataRefreshStatus.Succeeded, later.Status);
        Assert.Equal((3L, 1L, 1L), Counts(later));
        Assert.Equal(1, Deleted(later));

        // The row that left the input is gone and another came, so the table holds as many rows as before.
        Assert.Equal((3L, 3L), Table(later));
        Assert.Equal(
            new object?[][] { [1L, "acme", 11m], [3L, "acme", null], [4L, "initech", 40m] },
            await PublishedAsync(sales));

        var publication = (await Refreshes.GetStateAsync(sales.Id)).Publication!;
        Assert.Equal(ExecutionOf(later).Id, publication.ExecutionId);
        Assert.Equal(3, publication.RowCount);
        Assert.True(publication.PublishedAt > ExecutionOf(first).CompletedAt);
    }

    [Fact]
    public async Task RefreshingAgainWithNothingChangedPublishesAgainAndWritesNoRow()
    {
        var (_, sales) = await RegisterSalesAsync();
        await Refreshes.RefreshAsync(sales.Id);
        var rows = await PublishedAsync(sales);

        var again = await Refreshes.RefreshAsync(sales.Id);

        Assert.Equal(DataRefreshStatus.Succeeded, again.Status);
        Assert.Equal((3L, 0L, 0L), Counts(again));
        Assert.Equal(0, Deleted(again));
        Assert.Equal((3L, 3L), Table(again));
        Assert.Equal(rows, await PublishedAsync(sales));
        var publication = (await Refreshes.GetStateAsync(sales.Id)).Publication!;
        Assert.Equal((ExecutionOf(again).Id, 3L), (publication.ExecutionId, publication.RowCount));
    }

    [Fact]
    public async Task EveryRefreshLeavesTheTableWithExactlyWhatTheInputReturnsAlsoWhenThatIsNothing()
    {
        var (orders, sales) = await RegisterSalesAsync();
        await Refreshes.RefreshAsync(sales.Id);

        // One order leaves the input, and the rows that stay are not written again.
        await RemoveOrderAsync(orders, 2);
        var fewer = await Refreshes.RefreshAsync(sales.Id);
        var afterFewer = await PublishedAsync(sales);

        // Then the input returns nothing at all.
        await RemoveOrderAsync(orders, 1);
        await RemoveOrderAsync(orders, 3);
        var none = await Refreshes.RefreshAsync(sales.Id);

        Assert.Equal(DataRefreshStatus.Succeeded, fewer.Status);
        Assert.Equal((2L, 0L, 0L), Counts(fewer));
        Assert.Equal(1, Deleted(fewer));
        Assert.Equal((3L, 2L), Table(fewer));
        Assert.Equal(new object?[][] { [1L, "acme", 10.5m], [3L, "acme", null] }, afterFewer);

        // An input without rows is no failure: it empties the table.
        Assert.Equal(DataRefreshStatus.Succeeded, none.Status);
        Assert.Equal((0L, 0L, 0L), Counts(none));
        Assert.Equal(2, Deleted(none));
        Assert.Equal((2L, 0L), Table(none));
        Assert.Empty(await PublishedAsync(sales));
        Assert.Equal(0, (await Refreshes.GetStateAsync(sales.Id)).Publication!.RowCount);
    }

    [Fact]
    public async Task ARefreshKeepsTheTableThatOthersReadAndTheNextOneReadsWhatItPublished()
    {
        var (orders, sales) = await RegisterSalesAsync();
        var activity = await RegisterActivityAsync(sales);
        var totals = DataTransformationInternalDefinition.OutputTableOf(activity.Id);

        // Nothing is published yet, so the transformation that reads it has nothing to add up.
        var empty = await Refreshes.RefreshAsync(activity.Id);
        await Refreshes.RefreshAsync(sales.Id);
        var filled = await Refreshes.RefreshAsync(activity.Id);
        var first = await RowsAsync(totals, "customer", "total");

        // The table is loaded again, not made again: what reads it is still there.
        await SetAmountAsync(orders, 3, 5m);
        var again = await Refreshes.RefreshAsync(sales.Id);
        await Refreshes.RefreshAsync(activity.Id);
        var second = await RowsAsync(totals, "customer", "total");

        Assert.Equal((DataRefreshStatus.Succeeded, (0L, 0L, 0L)), (empty.Status, Counts(empty)));
        Assert.Equal((DataRefreshStatus.Succeeded, (2L, 2L, 0L)), (filled.Status, Counts(filled)));
        Assert.Equal(
            new object?[][] { ["acme", 10.5m], ["globex", 20m] }, first.OrderBy(row => (string)row[0]!).ToArray());
        Assert.Equal(DataRefreshStatus.Succeeded, again.Status);
        Assert.Equal(
            new object?[][] { ["acme", 15.5m], ["globex", 20m] }, second.OrderBy(row => (string)row[0]!).ToArray());
        Assert.Empty(await Transformations.GetProblemsAsync(sales.Id));
        Assert.Empty(await Transformations.GetProblemsAsync(activity.Id));
    }

    [Fact]
    public async Task TheFirstRefreshAfterTheDefinitionChangedBringsTheTableToWhatTheNewSqlReturnsAndKeepsTheRowsThatStay()
    {
        var (orders, sales) = await RegisterSalesAsync();
        await Refreshes.RefreshAsync(sales.Id);

        // The new SQL no longer returns order 2.
        await Transformations.ChangeAsync(Changed(sales, sql: SalesSql(orders) + " WHERE order_id <> 2"));
        var changed = await Refreshes.GetStateAsync(sales.Id);
        var rowsOfBefore = await PublishedAsync(sales);
        var first = await Refreshes.RefreshAsync(sales.Id);
        var afterFirst = await PublishedAsync(sales);

        // An order that leaves the input after that is deleted in the same way.
        await RemoveOrderAsync(orders, 3);
        var second = await Refreshes.RefreshAsync(sales.Id);

        // Until it is refreshed, the table holds what the revision before produced, and says so.
        Assert.Equal((1, 3L), (changed.Publication!.Revision, changed.Publication.RowCount));
        Assert.Equal(3, rowsOfBefore.Length);

        // The table is not emptied for the new revision: the two rows that stay are not written
        // again, and the one the new SQL no longer returns is deleted.
        Assert.Equal(DataRefreshStatus.Succeeded, first.Status);
        Assert.Equal(2, ExecutionOf(first).Revision);
        Assert.Equal((2L, 0L, 0L), Counts(first));
        Assert.Equal(1, Deleted(first));
        Assert.Equal(new long[] { 1, 3 }, afterFirst.Select(row => (long)row[0]!));
        Assert.Equal((3L, 2L), Table(first));

        Assert.Equal((DataRefreshStatus.Succeeded, (1L, 0L, 0L)), (second.Status, Counts(second)));
        Assert.Equal(1, Deleted(second));
        Assert.Equal((2L, 1L), Table(second));
        Assert.Equal(new long[] { 1 }, (await PublishedAsync(sales)).Select(row => (long)row[0]!));
        Assert.Equal(2, (await Refreshes.GetStateAsync(sales.Id)).Publication!.Revision);
    }

    // A refresh that does not succeed

    [Fact]
    public async Task AnInputTheLoadRefusesFailsTheRefreshAndLeavesTheTableAndWhatIsRecordedOfIt()
    {
        var (orders, sales) = await RegisterSalesThatNeedAnAmountAsync();
        await Refreshes.RefreshAsync(sales.Id);
        var published = await Refreshes.GetStateAsync(sales.Id);
        var rows = await PublishedAsync(sales);

        await SetAmountAsync(orders, 2, null);
        await AddOrderAsync(orders, 4, "initech", 40m);
        var failed = await Refreshes.RefreshAsync(sales.Id);

        Assert.Equal(DataRefreshStatus.Failed, failed.Status);
        Assert.NotNull(failed.CompletedAt);
        var execution = ExecutionOf(failed);
        Assert.Equal(DataRefreshStatus.Failed, execution.Status);
        Assert.Equal(
            $"Its input was refused. 1 row of transform.v_input_{sales.Id} has no value in 'amount', which " +
            $"warehouse.{sales.Id} requires.",
            execution.Reason);
        Assert.NotNull(execution.CompletedAt);
        Assert.Equal((null, null, null), Counts(failed));

        // It says what the table held when it looked, which is what it still holds, and nothing of afterwards.
        Assert.Equal((3L, null), Table(failed));

        // The table holds what it held, and what is recorded of it has not moved.
        Assert.Equal(rows, await PublishedAsync(sales));
        var state = await Refreshes.GetStateAsync(sales.Id);
        Assert.Equal(published.Publication, state.Publication);
        Assert.Equal(execution, state.LatestExecution);

        // Once the input is right again, the next refresh publishes it.
        await SetAmountAsync(orders, 2, 22m);
        var recovered = await Refreshes.RefreshAsync(sales.Id);
        Assert.Equal(DataRefreshStatus.Succeeded, recovered.Status);
        Assert.Equal((4L, 1L, 1L), Counts(recovered));
        Assert.Equal((3L, 4L), Table(recovered));
        Assert.Equal(ExecutionOf(recovered).Id, (await Refreshes.GetStateAsync(sales.Id)).Publication!.ExecutionId);
    }

    [Fact]
    public async Task SettingTheDatabaseUpMakesTheProceduresAgainThatAreNotTheOnesAbcDwGenerates()
    {
        var (orders, sales) = await RegisterSalesAsync();
        await Refreshes.RefreshAsync(sales.Id);
        var objects = new DataTransformationInternalDefinition((await Transformations.GetAsync(sales.Id))!, Dialect, EnvironmentValues.None);
        var (create, load, delete) = (objects.CreateProcedure.Name, objects.LoadProcedure.Name, objects.DeleteProcedure.Name);
        var database = new AbcDwDatabase(Controller);

        // What other tests of the class left is made again first, so that what follows is of this one.
        await database.SetUpAsync();
        Assert.Empty((await database.PlanSetUpAsync()).Commands);
        Assert.Empty((await database.GetStateAsync()).OutdatedProcedures);

        // A load as a version of AbcDw left it that only added and changed rows, and a procedure that is gone.
        await Controller.ExecuteAsync(new CreateOrReplaceProcedureCommand(new SqlProcedure
        {
            Name = load,
            Definition =
                $"INSERT INTO {Dialect.Quote(TableOf(sales))} (order_id, customer, amount) " +
                $"SELECT order_id, customer, amount FROM {Dialect.Quote(objects.InputView.Name)} WHERE order_id > 1000;",
            RunsAs = objects.LoadProcedure.RunsAs,
        }));
        await Controller.ExecuteAsync(new DropObjectCommand(delete, SqlObjectKind.Procedure));
        await RemoveOrderAsync(orders, 2);

        // The database lacks nothing, and says which procedures are behind. Until it is set up
        // the transformation is not refreshed, and says where that is done.
        var before = await database.GetStateAsync();
        var failed = await Refreshes.RefreshAsync(sales.Id);
        Assert.True(before.IsSetUp);
        Assert.Equal([load, delete], before.OutdatedProcedures);
        Assert.Equal(DataRefreshStatus.Failed, failed.Status);
        Assert.EndsWith("Setting up the database on the Administration page makes it again.", ExecutionOf(failed).Reason);

        // Nothing is made again while a refresh runs.
        var plan = await database.PlanSetUpAsync();
        await using (var held = await Controller.TryLockAsync("abcdw_refresh"))
        {
            Assert.NotNull(held);
            var busy = await Assert.ThrowsAsync<SqlBatchException>(() => database.SetUpAsync());
            Assert.Equal(
                "A refresh is running. The procedures of the transformations cannot be made again until it has ended.",
                busy.Failure.Reason);
        }

        Assert.Equal([load, delete], (await database.GetStateAsync()).OutdatedProcedures);

        // Setting up makes the two again and nothing else: the one that is as generated is left alone.
        var steps = plan.Commands.Select(SqlCommandDescriptions.Describe).ToArray();
        Assert.Equal(3, steps.Length);
        Assert.Equal([$"Create or replace procedure {Label(load)}", $"Create or replace procedure {Label(delete)}"], steps[1..]);
        Assert.DoesNotContain(steps, step => step.Contains(create.Name, StringComparison.Ordinal));
        await database.SetUpAsync();

        Assert.Empty((await database.GetStateAsync()).OutdatedProcedures);
        Assert.Empty((await database.PlanSetUpAsync()).Commands);
        Assert.Empty(await Transformations.GetProblemsAsync(sales.Id));

        // The table kept its rows, and the load is the one that deletes what left the input.
        var refreshed = await Refreshes.RefreshAsync(sales.Id);
        Assert.Equal(DataRefreshStatus.Succeeded, refreshed.Status);
        Assert.Equal((3L, 2L), Table(refreshed));
        Assert.Equal(1, Deleted(refreshed));
    }

    [Fact]
    public async Task ATransformationThatNoLongerAgreesWithTheDatabaseIsNotLoaded()
    {
        var (orders, sales) = await RegisterSalesAsync();
        await Refreshes.RefreshAsync(sales.Id);
        var published = await Refreshes.GetStateAsync(sales.Id);
        var load = DataTransformationInternalDefinition.LoadProcedureOf(sales.Id);

        // A procedure that someone put in place of the one AbcDw generates would empty the table.
        await Controller.ExecuteAsync(new CreateOrReplaceProcedureCommand(
            new SqlProcedure { Name = load, Definition = $"DELETE FROM {Dialect.Quote(TableOf(sales))};" }));
        await AddOrderAsync(orders, 4, "initech", 40m);
        var failed = await Refreshes.RefreshAsync(sales.Id);

        Assert.Equal(DataRefreshStatus.Failed, failed.Status);
        Assert.Equal(
            "It no longer agrees with what is registered, so it was not refreshed. " +
            $"The procedure that loads its table, {Label(load)}, is not the one AbcDw generates for what is registered. " +
            "Setting up the database on the Administration page makes it again.",
            ExecutionOf(failed).Reason);

        // It did not get as far as looking at its table.
        Assert.Equal((null, null), Table(failed));
        Assert.Equal(3, (await PublishedAsync(sales)).Length);
        Assert.Equal(published.Publication, (await Refreshes.GetStateAsync(sales.Id)).Publication);
    }

    [Fact]
    public async Task AValueTheTableCannotHoldFailsTheRefreshInTheWordsOfTheDatabase()
    {
        var orders = await CreateOrdersAsync();
        var plain = Sales(orders);
        var sales = new DataTransformation
        {
            Id = plain.Id,
            InputSql = plain.InputSql,
            Columns = [plain.Columns[0], Column("customer", SqlDataKind.String, maxLength: 5), plain.Columns[2]],
            MergeKeyColumns = plain.MergeKeyColumns,
        };
        await Transformations.RegisterAsync(sales);

        var failed = await Refreshes.RefreshAsync(sales.Id);

        // The customer "globex" is one character longer than the column was registered to hold.
        Assert.Equal(DataRefreshStatus.Failed, failed.Status);
        Assert.False(string.IsNullOrWhiteSpace(ExecutionOf(failed).Reason));
        Assert.DoesNotContain("Its input was refused", ExecutionOf(failed).Reason);
        Assert.Equal((0L, null), Table(failed));
        Assert.Empty(await PublishedAsync(sales));
        var state = await Refreshes.GetStateAsync(sales.Id);
        Assert.Null(state.Publication);
        Assert.Equal(ExecutionOf(failed), state.LatestExecution);
    }

    // What stops a refresh from being recorded at all

    [Fact]
    public async Task ATransformationThatIsNotRegisteredCannotBeRefreshedOrAskedAfter()
    {
        var id = Unique("missing");

        var refresh = await Assert.ThrowsAsync<InvalidOperationException>(() => Refreshes.RefreshAsync(id));
        var state = await Assert.ThrowsAsync<InvalidOperationException>(() => Refreshes.GetStateAsync(id));
        var history = await Assert.ThrowsAsync<InvalidOperationException>(() => Refreshes.ListExecutionsAsync(id, 10));

        Assert.All([refresh, state, history], refusal => Assert.Equal($"Transformation '{id}' is not registered.", refusal.Message));
        Assert.Equal(0, await RecordedExecutionsOfAsync(id));
        await Assert.ThrowsAsync<ArgumentException>(() => Refreshes.RefreshAsync("Not An Id"));
    }

    [Fact]
    public async Task ARefreshThatIsCancelledBeforeItStartsRecordsNothing()
    {
        var (_, sales) = await RegisterSalesAsync();
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => Refreshes.RefreshAsync(sales.Id, cancellationToken: cancelled.Token));

        Assert.Equal(0, await RecordedExecutionsOfAsync(sales.Id));
        Assert.Empty(await PublishedAsync(sales));
    }

    [Fact]
    public async Task NothingCanBeRefreshedOrReadUntilTheDatabaseIsSetUp()
    {
        var empty = await Engine.CreateEmptyDatabaseAsync();
        await using var disposal = empty as IAsyncDisposable;
        var refreshes = new DataRefreshController(empty);

        await Assert.ThrowsAsync<DatabaseNotSetUpException>(() => refreshes.RefreshAsync("sales"));
        await Assert.ThrowsAsync<DatabaseNotSetUpException>(() => refreshes.RefreshAllAsync());
        await Assert.ThrowsAsync<DatabaseNotSetUpException>(() => refreshes.EndInterruptedRunsAsync());
        await Assert.ThrowsAsync<DatabaseNotSetUpException>(() => refreshes.GetStateAsync("sales"));
        await Assert.ThrowsAsync<DatabaseNotSetUpException>(() => refreshes.ListExecutionsAsync("sales", 10));
        await Assert.ThrowsAsync<DatabaseNotSetUpException>(() => refreshes.ListRunsAsync(10));
        await Assert.ThrowsAsync<DatabaseNotSetUpException>(() => refreshes.GetRunAsync(Guid.NewGuid()));

        await new AbcDwDatabase(empty).SetUpAsync();
        Assert.Equal(0, (await refreshes.ListRunsAsync(10)).TotalCount);
        Assert.Null(await refreshes.GetRunAsync(Guid.NewGuid()));
    }

    // Reading what was recorded

    [Fact]
    public async Task ARunIsReadBackAsItWasReturnedAndRunsAreListedNewestFirst()
    {
        var (_, sales) = await RegisterSalesAsync();
        var first = await Refreshes.RefreshAsync(sales.Id, context: new SqlContext { User = "ada" });
        var second = await Refreshes.RefreshAsync(sales.Id, context: new SqlContext { User = "grace" });

        var read = await Refreshes.GetRunAsync(first.Id);
        var listed = await Refreshes.ListRunsAsync(GetRowsQuery.MaxLimit);
        var one = await Refreshes.ListRunsAsync(1);

        Assert.NotNull(read);
        Assert.Equal(
            (first.Id, first.Status, first.RequestedBy, first.StartedAt, first.CompletedAt),
            (read.Id, read.Status, read.RequestedBy, read.StartedAt, read.CompletedAt));
        Assert.Equal(first.Executions, read.Executions);
        Assert.Null(await Refreshes.GetRunAsync(Guid.NewGuid()));

        // The other tests of the class have refreshed in this database too, so only the order of these two is known.
        var ids = listed.Items.Select(run => run.Id).ToList();
        Assert.True(ids.IndexOf(second.Id) >= 0 && ids.IndexOf(second.Id) < ids.IndexOf(first.Id));
        Assert.Equal(listed.Items.Select(run => run.StartedAt).OrderDescending(), listed.Items.Select(run => run.StartedAt));
        Assert.True(listed.TotalCount >= 2);
        Assert.Equal(second.Executions, listed.Items[ids.IndexOf(second.Id)].Executions);
        Assert.Single(one.Items);
        Assert.True(one.TotalCount >= listed.TotalCount);
    }

    [Fact]
    public async Task TheExecutionsOfATransformationAreListedNewestFirst()
    {
        var (orders, sales) = await RegisterSalesThatNeedAnAmountAsync();
        var first = await Refreshes.RefreshAsync(sales.Id);
        await SetAmountAsync(orders, 1, null);
        var second = await Refreshes.RefreshAsync(sales.Id);
        await SetAmountAsync(orders, 1, 1m);
        var third = await Refreshes.RefreshAsync(sales.Id);

        var all = await Refreshes.ListExecutionsAsync(sales.Id, 10);
        var last = await Refreshes.ListExecutionsAsync(sales.Id, 2, offset: 2);

        Assert.Equal(3, all.TotalCount);
        Assert.Equal(
            new[] { ExecutionOf(third), ExecutionOf(second), ExecutionOf(first) }, all.Items);
        Assert.Equal(
            [DataRefreshStatus.Succeeded, DataRefreshStatus.Failed, DataRefreshStatus.Succeeded],
            all.Items.Select(execution => execution.Status));
        Assert.Equal(3, last.TotalCount);
        Assert.Equal(new[] { ExecutionOf(first) }, last.Items);
    }

    [Fact]
    public async Task ARemovedTransformationLeavesItsRunsAndOneOfTheSameIdStartsWithNoneOfItsOwn()
    {
        var (_, sales) = await RegisterSalesAsync();
        var run = await Refreshes.RefreshAsync(sales.Id);

        await Transformations.RemoveAsync(sales.Id);
        var kept = await Refreshes.GetRunAsync(run.Id);
        await Transformations.RegisterAsync(sales);
        var state = await Refreshes.GetStateAsync(sales.Id);
        var history = await Refreshes.ListExecutionsAsync(sales.Id, 10);

        // The run still says what it did to a transformation that is gone.
        Assert.Equal(run.Executions, kept!.Executions);
        Assert.Equal(1, await RecordedExecutionsOfAsync(sales.Id));

        // What the table of the removed transformation held went with it.
        Assert.Null(state.Publication);
        Assert.Null(state.LatestExecution);
        Assert.Equal(0, history.TotalCount);

        var again = await Refreshes.RefreshAsync(sales.Id);
        Assert.Equal(ExecutionOf(again), Assert.Single((await Refreshes.ListExecutionsAsync(sales.Id, 10)).Items));
        Assert.Equal(2, await RecordedExecutionsOfAsync(sales.Id));
    }
}
