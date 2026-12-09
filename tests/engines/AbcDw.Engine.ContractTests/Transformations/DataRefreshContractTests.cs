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
        Assert.False(run.Reload);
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

        // The table was empty before, holds the three rows now, and was not emptied on the way.
        Assert.Equal((0L, 3L, false), Table(run));
        Assert.Equal(DataRefreshType.Single, run.Type);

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
    public async Task ALaterRefreshAddsNewRowsChangesTheOnesThatChangedAndKeepsTheOnesThatLeftTheInput()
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

        // The row that left the input is kept, so the table holds one row more than before.
        Assert.Equal((3L, 4L, false), Table(later));
        Assert.Equal(
            new object?[][] { [1L, "acme", 11m], [2L, "globex", 20m], [3L, "acme", null], [4L, "initech", 40m] },
            await PublishedAsync(sales));

        var publication = (await Refreshes.GetStateAsync(sales.Id)).Publication!;
        Assert.Equal(ExecutionOf(later).Id, publication.ExecutionId);
        Assert.Equal(4, publication.RowCount);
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
        Assert.Equal((3L, 3L, false), Table(again));
        Assert.Equal(rows, await PublishedAsync(sales));
        var publication = (await Refreshes.GetStateAsync(sales.Id)).Publication!;
        Assert.Equal((ExecutionOf(again).Id, 3L), (publication.ExecutionId, publication.RowCount));
    }

    [Fact]
    public async Task AReloadLeavesTheTableWithExactlyWhatTheInputReturns()
    {
        var (orders, sales) = await RegisterSalesAsync();
        await Refreshes.RefreshAsync(sales.Id);
        await RemoveOrderAsync(orders, 2);

        var kept = await Refreshes.RefreshAsync(sales.Id);
        var afterKept = await PublishedAsync(sales);
        var reloaded = await Refreshes.RefreshAsync(sales.Id, reload: true);

        // A refresh keeps a row that left the input, and a reload does not.
        Assert.False(kept.Reload);
        Assert.Equal(new long[] { 1, 2, 3 }, afterKept.Select(row => (long)row[0]!));
        Assert.Equal((3L, 3L, false), Table(kept));
        Assert.True(reloaded.Reload);
        Assert.Equal(DataRefreshStatus.Succeeded, reloaded.Status);
        Assert.Equal((2L, 2L, 0L), Counts(reloaded));

        // Only a reload leaves a table with fewer rows than it had, and the execution says that it was one.
        Assert.Equal((3L, 2L, true), Table(reloaded));
        Assert.Equal(new object?[][] { [1L, "acme", 10.5m], [3L, "acme", null] }, await PublishedAsync(sales));
        Assert.Equal(2, (await Refreshes.GetStateAsync(sales.Id)).Publication!.RowCount);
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

        // The table is emptied and filled, not made again: what reads it is still there.
        await SetAmountAsync(orders, 3, 5m);
        var reloaded = await Refreshes.RefreshAsync(sales.Id, reload: true);
        await Refreshes.RefreshAsync(activity.Id);
        var second = await RowsAsync(totals, "customer", "total");

        Assert.Equal((DataRefreshStatus.Succeeded, (0L, 0L, 0L)), (empty.Status, Counts(empty)));
        Assert.Equal((DataRefreshStatus.Succeeded, (2L, 2L, 0L)), (filled.Status, Counts(filled)));
        Assert.Equal(
            new object?[][] { ["acme", 10.5m], ["globex", 20m] }, first.OrderBy(row => (string)row[0]!).ToArray());
        Assert.Equal(DataRefreshStatus.Succeeded, reloaded.Status);
        Assert.Equal(
            new object?[][] { ["acme", 15.5m], ["globex", 20m] }, second.OrderBy(row => (string)row[0]!).ToArray());
        Assert.Empty(await Transformations.GetProblemsAsync(sales.Id));
        Assert.Empty(await Transformations.GetProblemsAsync(activity.Id));
    }

    [Fact]
    public async Task TheFirstRefreshAfterTheDefinitionChangedEmptiesTheTableAndTheNextDoesNot()
    {
        var (orders, sales) = await RegisterSalesAsync();
        await Refreshes.RefreshAsync(sales.Id);

        // The new SQL no longer returns order 2.
        await Transformations.ChangeAsync(Changed(sales, sql: SalesSql(orders) + " WHERE order_id <> 2"));
        var changed = await Refreshes.GetStateAsync(sales.Id);
        var rowsOfBefore = await PublishedAsync(sales);
        var first = await Refreshes.RefreshAsync(sales.Id);
        var afterFirst = await PublishedAsync(sales);

        // An order that leaves the input after that is kept, as a refresh keeps it.
        await RemoveOrderAsync(orders, 3);
        var second = await Refreshes.RefreshAsync(sales.Id);

        // Until it is refreshed, the table holds what the revision before produced, and says so.
        Assert.Equal((1, 3L), (changed.Publication!.Revision, changed.Publication.RowCount));
        Assert.Equal(3, rowsOfBefore.Length);

        Assert.Equal((DataRefreshStatus.Succeeded, false), (first.Status, first.Reload));
        Assert.Equal(2, ExecutionOf(first).Revision);
        Assert.Equal((2L, 2L, 0L), Counts(first));
        Assert.Equal(new long[] { 1, 3 }, afterFirst.Select(row => (long)row[0]!));

        // The run was not asked to reload, and the execution says that the table was emptied all the same.
        Assert.Equal((3L, 2L, true), Table(first));

        Assert.Equal((DataRefreshStatus.Succeeded, (1L, 0L, 0L)), (second.Status, Counts(second)));
        Assert.Equal((2L, 2L, false), Table(second));
        Assert.Equal(new long[] { 1, 3 }, (await PublishedAsync(sales)).Select(row => (long)row[0]!));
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
        Assert.Equal((3L, null, null), Table(failed));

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
        Assert.Equal((3L, 4L, false), Table(recovered));
        Assert.Equal(ExecutionOf(recovered).Id, (await Refreshes.GetStateAsync(sales.Id)).Publication!.ExecutionId);
    }

    [Fact]
    public async Task ARuleTheValidationFunctionFindsBrokenUndoesWhatWasLoaded()
    {
        var (orders, sales) = await RegisterSalesAsync();
        string Rule(string name, string says, string where) =>
            $"SELECT CAST('{name}' AS varchar(200)) AS {Dialect.Quote("rule")}, " +
            $"CAST('{says}' AS varchar(2000)) AS {Dialect.Quote("message")}, " +
            $"CAST(COUNT(*) AS bigint) AS {Dialect.Quote("row_count")} " +
            $"FROM {Dialect.Quote(TableOf(sales))} WHERE {where} HAVING COUNT(*) > 0";

        // A validation function with rules of its own returns what every such function returns.
        await Controller.ExecuteAsync(new CreateOrReplaceFunctionCommand(new SqlFunction
        {
            Name = DataTransformationInternalDefinition.ValidateFunctionOf(sales.Id),
            ReturnColumns = DataTransformationInternalDefinition.ValidationColumns,
            Definition =
                Rule("amount_cap", "An amount is over 100.", "amount > 100") + " UNION ALL " +
                Rule("known_customer", "A customer is not one of ours.", "customer = 'nobody'"),
        }));
        var first = await Refreshes.RefreshAsync(sales.Id);
        var published = await Refreshes.GetStateAsync(sales.Id);

        await SetAmountAsync(orders, 2, 500m);
        await AddOrderAsync(orders, 4, "nobody", 600m);
        var failed = await Refreshes.RefreshAsync(sales.Id);

        Assert.Equal(DataRefreshStatus.Succeeded, first.Status);
        Assert.Equal(DataRefreshStatus.Failed, failed.Status);
        var reason = ExecutionOf(failed).Reason!;
        Assert.StartsWith("Its validation function found 2 broken rules, so nothing was published. ", reason);
        Assert.Contains("amount_cap: An amount is over 100. (2 rows)", reason);
        Assert.Contains("known_customer: A customer is not one of ours. (1 row)", reason);

        // The rows were loaded and counted as broken, and then undone: the table holds its three rows.
        Assert.Equal((3L, null, null), Table(failed));
        Assert.Equal(new object?[][] { [1L, "acme", 10.5m], [2L, "globex", 20m], [3L, "acme", null] }, await PublishedAsync(sales));
        Assert.Equal(published.Publication, (await Refreshes.GetStateAsync(sales.Id)).Publication);

        // With the rules kept again, the same function lets the rows through.
        await SetAmountAsync(orders, 2, 50m);
        await RemoveOrderAsync(orders, 4);
        var kept = await Refreshes.RefreshAsync(sales.Id);
        Assert.Equal(DataRefreshStatus.Succeeded, kept.Status);
        Assert.Equal(50m, (await PublishedAsync(sales))[1][2]);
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
            $"The procedure that loads its table, {Label(load)}, is not the one AbcDw generates for what is registered.",
            ExecutionOf(failed).Reason);

        // It did not get as far as looking at its table.
        Assert.Equal((null, null, null), Table(failed));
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
            IdColumns = plain.IdColumns,
        };
        await Transformations.RegisterAsync(sales);

        var failed = await Refreshes.RefreshAsync(sales.Id);

        // The customer "globex" is one character longer than the column was registered to hold.
        Assert.Equal(DataRefreshStatus.Failed, failed.Status);
        Assert.False(string.IsNullOrWhiteSpace(ExecutionOf(failed).Reason));
        Assert.DoesNotContain("Its input was refused", ExecutionOf(failed).Reason);
        Assert.Equal((0L, null, null), Table(failed));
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
        var second = await Refreshes.RefreshAsync(sales.Id, reload: true, context: new SqlContext { User = "grace" });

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
