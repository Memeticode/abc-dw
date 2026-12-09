using Xunit;

namespace AbcDw.Engine.ContractTests;

/// <summary>
/// Runs over several transformations: their order, what becomes of the ones that read one
/// that failed, that one run runs at a time, and what a run that was cancelled or left
/// unfinished records.
/// </summary>
public abstract class DataRefreshRunContractTests(SqlEngineFixture engine) : RefreshContractTests(engine)
{
    // A run over several transformations

    private static (string, int, bool, DataRefreshStatus)[] Outline(DataRefreshRun run) => run.Executions
        .Select(execution => (execution.TransformationId, execution.Position, execution.Requested, execution.Status))
        .ToArray();

    private static DataRefreshExecution ExecutionOf(DataRefreshRun run, DataTransformation transformation) =>
        Assert.Single(run.Executions, execution => execution.TransformationId == transformation.Id);

    [Fact]
    public async Task ARefreshWithWhatItReadsRefreshesThoseFirstAndSaysWhichWasAskedFor()
    {
        var (_, sales) = await RegisterSalesAsync();
        var activity = await RegisterActivityAsync(sales);
        var totals = DataTransformationInternalDefinition.OutputTableOf(activity.Id);

        var run = await Refreshes.RefreshAsync(activity.Id, withUpstream: true);

        // Refreshed alone, the activity would have added up a table that holds nothing yet.
        Assert.Equal((DataRefreshScope.SelectedWithUpstream, DataRefreshStatus.Succeeded), (run.Scope, run.Status));
        Assert.Equal(
            [(sales.Id, 0, false, DataRefreshStatus.Succeeded), (activity.Id, 1, true, DataRefreshStatus.Succeeded)],
            Outline(run));
        var (first, second) = (run.Executions[0], run.Executions[1]);
        Assert.Equal((3L, 3L, 0L), (first.RowsRead, first.RowsAdded, first.RowsChanged));
        Assert.Equal((2L, 2L, 0L), (second.RowsRead, second.RowsAdded, second.RowsChanged));
        Assert.All(run.Executions, execution => Assert.Equal(run.StartedAt, execution.RunStartedAt));
        Assert.True(first.CompletedAt <= second.StartedAt);
        Assert.Equal(
            new object?[][] { ["acme", 10.5m], ["globex", 20m] },
            (await RowsAsync(totals, "customer", "total")).OrderBy(row => (string)row[0]!).ToArray());
        Assert.Equal(first.Id, (await Refreshes.GetStateAsync(sales.Id)).Publication!.ExecutionId);
        Assert.Equal(second, (await Refreshes.GetStateAsync(activity.Id)).LatestExecution);
    }

    [Fact]
    public async Task AReloadEmptiesEveryTableOfTheRun()
    {
        var (orders, sales) = await RegisterSalesAsync();
        var activity = await RegisterActivityAsync(sales);
        var totals = DataTransformationInternalDefinition.OutputTableOf(activity.Id);
        await Refreshes.RefreshAsync(activity.Id, withUpstream: true);

        // The one order of globex leaves the input.
        await RemoveOrderAsync(orders, 2);
        var kept = await Refreshes.RefreshAsync(activity.Id, withUpstream: true);
        var customersKept = (await RowsAsync(totals, "customer")).Select(row => (string)row[0]!).Order().ToArray();
        var reloaded = await Refreshes.RefreshAsync(activity.Id, reload: true, withUpstream: true);

        Assert.Equal(DataRefreshStatus.Succeeded, kept.Status);
        Assert.Equal(["acme", "globex"], customersKept);
        Assert.Equal((DataRefreshStatus.Succeeded, true), (reloaded.Status, reloaded.Reload));
        Assert.Equal(new long[] { 1, 3 }, (await PublishedAsync(sales)).Select(row => (long)row[0]!));
        Assert.Equal(new object?[][] { ["acme", 10.5m] }, await RowsAsync(totals, "customer", "total"));
    }

    [Fact]
    public async Task ATransformationThatFailsIsSkippedByThoseThatReadItAndNotByTheOthers()
    {
        // Two transformations that have nothing to do with each other, one that reads both,
        // and one that reads that one.
        var (northOrders, north) = await RegisterSalesThatNeedAnAmountAsync();
        var (southOrders, south) = await RegisterSalesThatNeedAnAmountAsync();
        var totals = await RegisterOverAsync(
            "totals",
            $"SELECT n.order_id, n.amount AS north, s.amount AS south FROM {Published(north)} n " +
            $"JOIN {Published(south)} s ON s.order_id = n.order_id",
            "order_id");
        var report = await RegisterOverAsync("report", $"SELECT order_id, north FROM {Published(totals)}", "order_id");
        var refused = "Its input was refused. ";

        var whole = await Refreshes.RefreshAsync(report.Id, withUpstream: true);
        var published = await Refreshes.GetStateAsync(totals.Id);

        // The north can no longer be loaded. The south can.
        await SetAmountAsync(northOrders, 1, null);
        await AddOrderAsync(southOrders, 4, "initech", 40m);
        var broken = await Refreshes.RefreshAsync(report.Id, withUpstream: true);
        var afterBroken = await Refreshes.GetStateAsync(totals.Id);

        // Now neither can.
        await SetAmountAsync(southOrders, 1, null);
        var worse = await Refreshes.RefreshAsync(report.Id, withUpstream: true);

        await SetAmountAsync(northOrders, 1, 1m);
        await SetAmountAsync(southOrders, 1, 1m);
        var mended = await Refreshes.RefreshAsync(report.Id, withUpstream: true);

        // Everything is refreshed, the two that read nothing of the run first, in the order of their IDs.
        Assert.Equal(DataRefreshStatus.Succeeded, whole.Status);
        Assert.Equal(
            [.. new[] { north.Id, south.Id }.Order(StringComparer.Ordinal), totals.Id, report.Id],
            whole.Executions.Select(execution => execution.TransformationId));
        Assert.Equal([false, false, false, true], whole.Executions.Select(execution => execution.Requested));
        Assert.All(whole.Executions, execution => Assert.Equal(DataRefreshStatus.Succeeded, execution.Status));

        // The one that failed keeps the other from nothing. What reads it is skipped, and so
        // is what reads that, and each says why.
        Assert.Equal(DataRefreshStatus.Failed, broken.Status);
        Assert.NotNull(broken.CompletedAt);
        Assert.Equal(DataRefreshStatus.Failed, ExecutionOf(broken, north).Status);
        Assert.StartsWith(refused, ExecutionOf(broken, north).Reason);
        Assert.Equal(DataRefreshStatus.Succeeded, ExecutionOf(broken, south).Status);
        Assert.Equal(4, (await Refreshes.GetStateAsync(south.Id)).Publication!.RowCount);
        var skipped = ExecutionOf(broken, totals);
        Assert.Equal(
            (DataRefreshStatus.Skipped, $"{north.Id}, which it reads, failed in this run."), (skipped.Status, skipped.Reason));
        Assert.Null(skipped.StartedAt);
        Assert.NotNull(skipped.CompletedAt);
        Assert.Equal((null, null, null), (skipped.RowsRead, skipped.RowsAdded, skipped.RowsChanged));
        Assert.Equal(
            (DataRefreshStatus.Skipped, $"{totals.Id}, which it reads, was skipped in this run."),
            (ExecutionOf(broken, report).Status, ExecutionOf(broken, report).Reason));

        // What was skipped holds what it held, and its latest execution says that it was skipped.
        Assert.Equal(published.Publication, afterBroken.Publication);
        Assert.Equal(ExecutionOf(whole, totals).Id, afterBroken.Publication!.ExecutionId);
        Assert.Equal(skipped, afterBroken.LatestExecution);

        // With both of the ones it reads failed, it names both.
        Assert.Equal(DataRefreshStatus.Failed, worse.Status);
        Assert.Equal(
            $"{string.Join(", ", new[] { north.Id, south.Id }.Order(StringComparer.Ordinal))}, which it reads, did not succeed in this run.",
            ExecutionOf(worse, totals).Reason);

        Assert.Equal(DataRefreshStatus.Succeeded, mended.Status);
        Assert.All(mended.Executions, execution => Assert.Equal(DataRefreshStatus.Succeeded, execution.Status));
        Assert.Equal(ExecutionOf(mended, totals).Id, (await Refreshes.GetStateAsync(totals.Id)).Publication!.ExecutionId);
    }

    [Fact]
    public async Task RefreshingAllRefreshesEveryTransformationEachAfterTheOnesItReads()
    {
        await UseDatabaseWithNothingRegisteredAsync();
        var nothing = await Refreshes.RefreshAllAsync();

        var (_, sales) = await RegisterSalesAsync();
        var activity = await RegisterActivityAsync(sales);
        var stock = Sales(await CreateOrdersAsync(), Unique("stock"));
        await Transformations.RegisterAsync(stock);
        var run = await Refreshes.RefreshAllAsync(context: new SqlContext { User = "ada" });

        // With nothing registered there is nothing to do, which is no failure.
        Assert.Equal((DataRefreshScope.All, DataRefreshStatus.Succeeded), (nothing.Scope, nothing.Status));
        Assert.Empty(nothing.Executions);
        Assert.NotNull(nothing.CompletedAt);

        // By their IDs alone the activity would come first. It reads the sales, so it comes after them.
        Assert.Equal((DataRefreshScope.All, DataRefreshStatus.Succeeded, "ada"), (run.Scope, run.Status, run.RequestedBy));
        Assert.Equal(
            [
                (sales.Id, 0, true, DataRefreshStatus.Succeeded),
                (activity.Id, 1, true, DataRefreshStatus.Succeeded),
                (stock.Id, 2, true, DataRefreshStatus.Succeeded),
            ],
            Outline(run));
        Assert.Equal((await Transformations.GetGraphAsync()).GetOrder(), run.Executions.Select(execution => execution.TransformationId));
        Assert.Equal(3, (await PublishedAsync(stock)).Length);
        Assert.Equal(2, (await Refreshes.GetStateAsync(activity.Id)).Publication!.RowCount);
    }

    // A circle cannot come about by registering. The record of what one transformation reads
    // is changed by hand here, so that two read each other.
    [Fact]
    public async Task TransformationsThatReadEachOtherInACircleAreNotRefreshedTogetherAndStandInNobodysWay()
    {
        var (_, sales) = await RegisterSalesAsync();
        var activity = await RegisterActivityAsync(sales);
        await InsertRowsAsync(
            new SqlObjectName("transformation_registry", "transformation_dependency"),
            ["transformation_id", "relation_schema", "relation_name", "kind"],
            [sales.Id, DataTransformationInternalDefinition.OutputSchema, activity.Id, "Transformation"]);
        var (_, others) = await RegisterSalesAsync();
        var otherActivity = await RegisterActivityAsync(others);

        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Refreshes.RefreshAsync(activity.Id, withUpstream: true));
        var apart = await Refreshes.RefreshAsync(otherActivity.Id, withUpstream: true);
        var alone = await Refreshes.RefreshAsync(activity.Id);

        Assert.Equal(
            $"The transformations cannot be put in order, because transformation '{activity.Id}' reads '{sales.Id}', " +
            $"which reads '{activity.Id}'.",
            refusal.Message);
        Assert.Equal(0, await RecordedExecutionsOfAsync(sales.Id));

        // A run that covers neither of them is not held up, and one of them can be refreshed by itself.
        Assert.Equal(DataRefreshStatus.Succeeded, apart.Status);
        Assert.Equal(DataRefreshStatus.Succeeded, alone.Status);
    }

    // One run at a time

    /// <summary>
    /// Holds up the load of a sales transformation: adds a row to its table, in a batch that
    /// is left open, under an ID the load is about to add, so that the load waits for the
    /// batch. Disposing the batch undoes the row and lets the load go on.
    /// </summary>
    private async Task<ISqlBatch> HoldUpAsync(DataTransformation sales)
    {
        var batch = await Controller.BeginBatchAsync();
        try
        {
            await batch.ExecuteAsync(new InsertRowsCommand(
                TableOf(sales), [new("order_id"), new("customer"), new("amount")], [[1L, "held up", 0m]]));
            return batch;
        }
        catch
        {
            await batch.DisposeAsync();
            throw;
        }
    }

    /// <summary>
    /// Waits until the newest run has got as far as loading a transformation, and returns the
    /// run as it is recorded then.
    /// </summary>
    private async Task<DataRefreshRun> WaitUntilLoadingAsync(DataTransformation transformation)
    {
        for (var attempt = 0; attempt < 600; attempt++)
        {
            var newest = (await Refreshes.ListRunsAsync(1)).Items.FirstOrDefault();
            if (newest is not null && newest.Executions.Any(execution =>
                    execution.TransformationId == transformation.Id && execution.Status is DataRefreshStatus.Running))
            {
                return newest;
            }

            await Task.Delay(50);
        }

        throw new TimeoutException($"No run got as far as loading '{transformation.Id}'.");
    }

    [Fact]
    public async Task WhileARunIsGoingOnNoOtherStartsAndNothingIsRegisteredOrRemoved()
    {
        var (orders, sales) = await RegisterSalesAsync();
        var registered = Sales(orders);
        await Transformations.RegisterAsync(registered);
        var late = Sales(orders);
        var busy = "A refresh is running. No transformation can be registered, changed, or removed until it has ended.";

        DataRefreshRun going;
        DataRefreshRun? whileGoing;
        InvalidOperationException second;
        InvalidOperationException all;
        SqlBatchException registering;
        SqlBatchException removing;
        SqlBatchException changing;
        SqlBatchPreview preview;
        int interrupted;
        DataRefreshRun run;
        var held = await HoldUpAsync(sales);
        var refresh = Refreshes.RefreshAsync(sales.Id, context: new SqlContext { User = "ada" });
        try
        {
            going = await WaitUntilLoadingAsync(sales);

            second = await Assert.ThrowsAsync<InvalidOperationException>(() => Refreshes.RefreshAsync(registered.Id));
            all = await Assert.ThrowsAsync<InvalidOperationException>(() => Refreshes.RefreshAllAsync());
            registering = await Assert.ThrowsAsync<SqlBatchException>(() => Transformations.RegisterAsync(late));
            removing = await Assert.ThrowsAsync<SqlBatchException>(() => Transformations.RemoveAsync(registered.Id));
            changing = await Assert.ThrowsAsync<SqlBatchException>(
                () => Transformations.ChangeAsync(Changed(registered, sql: SalesSql(orders) + " WHERE order_id > 0")));
            preview = await Controller.QueryAsync(
                new PreviewBatchQuery((await Transformations.PlanRegisterAsync(late)).Commands));
            interrupted = await Refreshes.EndInterruptedRunsAsync();
            whileGoing = await Refreshes.GetRunAsync(going.Id);
        }
        finally
        {
            // The load goes on once nothing holds it up.
            await held.DisposeAsync();
            run = await refresh;
        }

        // Whoever asks is told at once which run is in the way.
        Assert.Equal(
            $"A refresh is already running: run {going.Id}, started at {going.StartedAt.UtcDateTime:yyyy-MM-dd HH:mm:ss} UTC " +
            "by ada. Only one can run at a time.",
            second.Message);
        Assert.Equal(second.Message, all.Message);
        Assert.Equal(0, await RecordedExecutionsOfAsync(registered.Id));

        // Nothing is registered or removed meanwhile, and a preview says so.
        Assert.Equal((busy, 0), (registering.Failure.Reason, registering.Failure.CommandIndex));
        Assert.Equal((busy, 0), (removing.Failure.Reason, removing.Failure.CommandIndex));
        Assert.Equal((busy, 0), (changing.Failure.Reason, changing.Failure.CommandIndex));
        Assert.False(preview.WouldSucceed);
        Assert.Equal(busy, preview.Failure!.Reason);

        // The run that is going on is not taken for one that was left unfinished.
        Assert.Equal(0, interrupted);
        Assert.Equal(DataRefreshStatus.Running, whileGoing!.Status);

        // It ends as if nothing had been asked meanwhile, and what was refused can be done then.
        Assert.Equal((DataRefreshStatus.Succeeded, (3L, 3L, 0L)), (run.Status, Counts(run)));
        Assert.Null(await Transformations.GetAsync(late.Id));
        await Transformations.RegisterAsync(late);
        await Transformations.RemoveAsync(registered.Id);
        Assert.Equal(DataRefreshStatus.Succeeded, (await Refreshes.RefreshAsync(late.Id)).Status);
    }

    [Fact]
    public async Task ARefreshCannotStartWhileATransformationIsBeingRegisteredOrRemoved()
    {
        var (_, sales) = await RegisterSalesAsync();

        InvalidOperationException refusal;
        await using (var change = await Controller.BeginBatchAsync())
        {
            // What a batch that registers or removes a transformation does first.
            await change.ExecuteAsync(new ShareLockCommand("abcdw_refresh", "A refresh is running."));
            refusal = await Assert.ThrowsAsync<InvalidOperationException>(() => Refreshes.RefreshAsync(sales.Id));
        }

        Assert.Equal(
            "A refresh cannot start at this moment, because a transformation is being registered or removed, or another " +
            "refresh is starting. Try again.",
            refusal.Message);
        Assert.Equal(0, await RecordedExecutionsOfAsync(sales.Id));
        Assert.Equal(DataRefreshStatus.Succeeded, (await Refreshes.RefreshAsync(sales.Id)).Status);
    }

    [Fact]
    public async Task OfRefreshesAskedForAtTheSameMomentOneRunsAndTheOthersAreRefused()
    {
        var orders = await CreateOrdersAsync();
        var all = Enumerable.Range(0, 4).Select(_ => Sales(orders)).ToArray();
        foreach (var sales in all)
        {
            await Transformations.RegisterAsync(sales);
        }

        var asked = await Task.WhenAll(all.Select(async sales =>
        {
            try
            {
                return (Sales: sales, Run: (DataRefreshRun?)await Refreshes.RefreshAsync(sales.Id));
            }
            catch (InvalidOperationException)
            {
                return (Sales: sales, Run: (DataRefreshRun?)null);
            }
        }));

        Assert.Contains(asked, one => one.Run is not null);
        foreach (var (sales, run) in asked)
        {
            // One that ran published its rows, and one that was refused left no trace.
            Assert.Equal(run is null ? 0 : 3, (await PublishedAsync(sales)).Length);
            Assert.Equal(run is null ? 0 : 1, await RecordedExecutionsOfAsync(sales.Id));
            Assert.True(run is null || run.Status is DataRefreshStatus.Succeeded);
        }
    }

    // A run that is cancelled, and one that its host left unfinished

    [Fact]
    public async Task ARunThatIsCancelledUndoesTheLoadItWasAtAndStartsNoneOfTheOthers()
    {
        var (_, sales) = await RegisterSalesAsync();
        var copy = await RegisterOverAsync("copy", $"SELECT order_id, customer, amount FROM {Published(sales)}", "order_id");
        var activity = await RegisterActivityAsync(copy);
        using var cancel = new CancellationTokenSource();

        DataRefreshRun seen;
        DataRefreshRun run;
        var held = await HoldUpAsync(copy);
        var refresh = Refreshes.RefreshAsync(activity.Id, withUpstream: true, cancellationToken: cancel.Token);
        try
        {
            seen = await WaitUntilLoadingAsync(copy);
        }
        finally
        {
            cancel.Cancel();
            run = await refresh;
            await held.DisposeAsync();
        }

        // While it runs, the run says how far it has got.
        Assert.Equal((DataRefreshStatus.Running, null), (seen.Status, seen.CompletedAt));
        Assert.Equal(
            [
                (sales.Id, 0, false, DataRefreshStatus.Succeeded),
                (copy.Id, 1, false, DataRefreshStatus.Running),
                (activity.Id, 2, true, DataRefreshStatus.Pending),
            ],
            Outline(seen));
        Assert.Null(seen.Executions[2].StartedAt);

        // What was published before the run was cancelled stays published.
        Assert.Equal(DataRefreshStatus.Cancelled, run.Status);
        Assert.NotNull(run.CompletedAt);
        Assert.Equal(
            [DataRefreshStatus.Succeeded, DataRefreshStatus.Cancelled, DataRefreshStatus.Cancelled],
            run.Executions.Select(execution => execution.Status));
        Assert.Equal(
            [null, "It was cancelled before its rows were published.", "The run was cancelled before its turn came."],
            run.Executions.Select(execution => execution.Reason));
        Assert.NotNull(run.Executions[1].StartedAt);
        Assert.Null(run.Executions[2].StartedAt);
        Assert.All(run.Executions, execution => Assert.NotNull(execution.CompletedAt));
        Assert.Equal(3, (await PublishedAsync(sales)).Length);
        Assert.Empty(await PublishedAsync(copy));
        var state = await Refreshes.GetStateAsync(copy.Id);
        Assert.Null(state.Publication);
        Assert.Equal(run.Executions[1], state.LatestExecution);

        // The run that was cancelled is in nobody's way.
        var next = await Refreshes.RefreshAsync(activity.Id, withUpstream: true);
        Assert.Equal(DataRefreshStatus.Succeeded, next.Status);
        Assert.Equal(3, (await PublishedAsync(copy)).Length);
    }

    [Fact]
    public async Task ARunThatIsAskedToStopFromElsewhereStopsAsIfItsOwnProcessHadCancelledIt()
    {
        var (_, sales) = await RegisterSalesAsync();
        var activity = await RegisterActivityAsync(sales);

        // Whoever asks has nothing of the run but its ID: another host, or a command line.
        var elsewhere = new DataRefreshController(Controller);
        DataRefreshRun? asked;
        DataRefreshRun run;
        var held = await HoldUpAsync(sales);
        var refresh = Refreshes.RefreshAsync(activity.Id, withUpstream: true);
        try
        {
            var going = await WaitUntilLoadingAsync(sales);
            asked = await elsewhere.RequestCancelAsync(going.Id, new SqlContext { User = "grace" });
            run = await refresh;
        }
        finally
        {
            await held.DisposeAsync();
            await refresh;
        }

        Assert.Equal(DataRefreshStatus.Running, asked!.Status);
        Assert.NotNull(asked.CancelRequestedAt);
        Assert.Equal(DataRefreshStatus.Cancelled, run.Status);
        Assert.Equal(asked.CancelRequestedAt, run.CancelRequestedAt);
        Assert.Equal(
            ["It was cancelled before its rows were published.", "The run was cancelled before its turn came."],
            run.Executions.Select(execution => execution.Reason));
        Assert.Empty(await PublishedAsync(sales));

        // A run that has ended cannot be asked to stop, and one that is not there is not there.
        var late = await Assert.ThrowsAsync<InvalidOperationException>(() => elsewhere.RequestCancelAsync(run.Id));
        Assert.Equal($"Run {run.Id} cannot be cancelled because it has ended: it is recorded as cancelled.", late.Message);
        Assert.Null(await elsewhere.RequestCancelAsync(Guid.NewGuid()));
        Assert.Equal(DataRefreshStatus.Succeeded, (await Refreshes.RefreshAsync(sales.Id)).Status);
    }

    [Fact]
    public async Task ARunThatIsStartedIsRecordedBeforeAnythingIsLoadedAndCompletedOnce()
    {
        var (_, sales) = await RegisterSalesAsync();

        await using var started = await Refreshes.StartAsync(sales.Id);
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => Refreshes.RefreshAsync(sales.Id));
        var recorded = await Refreshes.GetRunAsync(started.Run.Id);
        var rowsBefore = await PublishedAsync(sales);
        var run = await started.CompleteAsync();

        Assert.Equal(DataRefreshStatus.Running, started.Run.Status);
        Assert.Equal(DataRefreshStatus.Pending, ExecutionOf(started.Run).Status);
        Assert.Equal(started.Run.Executions, recorded!.Executions);
        Assert.StartsWith($"A refresh is already running: run {started.Run.Id}", refused.Message);
        Assert.Empty(rowsBefore);
        Assert.Equal((started.Run.Id, DataRefreshStatus.Succeeded), (run.Id, run.Status));
        Assert.Equal(3, (await PublishedAsync(sales)).Length);
        await Assert.ThrowsAsync<InvalidOperationException>(() => started.CompleteAsync());
    }

    /// <summary>
    /// Records, by hand, a run as a host leaves it that stops in the middle: still running,
    /// with one execution that ended, one that was running, and one whose turn had not come.
    /// </summary>
    private async Task<Guid> RecordRunLeftUnfinishedAsync()
    {
        var startedAt = DateTimeOffset.UtcNow.AddMinutes(-5);
        var run = Guid.CreateVersion7(startedAt);
        await InsertRowsAsync(
            new SqlObjectName("transformation_registry", "refresh_run"),
            ["id", "scope", "reload", "status", "started_at"],
            [run, "All", false, "Running", startedAt]);
        await InsertRowsAsync(
            new SqlObjectName("transformation_registry", "refresh_execution"),
            [
                "id", "run_id", "run_started_at", "transformation_id", "position", "requested", "revision", "status",
                "started_at", "completed_at",
            ],
            [Guid.CreateVersion7(startedAt), run, startedAt, "first", 0, true, 1, "Succeeded", startedAt, startedAt],
            [Guid.CreateVersion7(startedAt), run, startedAt, "second", 1, true, 1, "Running", startedAt, null],
            [Guid.CreateVersion7(startedAt), run, startedAt, "third", 2, true, 1, "Pending", null, null]);
        return run;
    }

    [Fact]
    public async Task ARunThatItsHostLeftUnfinishedIsRecordedAsInterrupted()
    {
        var (_, sales) = await RegisterSalesAsync();
        var done = await Refreshes.RefreshAsync(sales.Id);
        var left = await RecordRunLeftUnfinishedAsync();
        var before = DateTimeOffset.UtcNow.AddSeconds(-1);

        var found = await Refreshes.EndInterruptedRunsAsync();
        var foundAgain = await Refreshes.EndInterruptedRunsAsync();
        var run = (await Refreshes.GetRunAsync(left))!;

        Assert.Equal((1, 0), (found, foundAgain));
        Assert.Equal(DataRefreshStatus.Interrupted, run.Status);
        Assert.InRange(run.CompletedAt!.Value, before, DateTimeOffset.UtcNow.AddSeconds(1));
        Assert.Equal(
            [DataRefreshStatus.Succeeded, DataRefreshStatus.Interrupted, DataRefreshStatus.Interrupted],
            run.Executions.Select(execution => execution.Status));
        Assert.Equal(
            [
                null,
                "The host that ran it stopped before it ended, so it published nothing.",
                "The host that ran its run stopped before its turn came.",
            ],
            run.Executions.Select(execution => execution.Reason));
        Assert.Equal(run.CompletedAt, run.Executions[1].CompletedAt);
        Assert.Null(run.Executions[2].StartedAt);

        // A run that ended is left as it is.
        var kept = (await Refreshes.GetRunAsync(done.Id))!;
        Assert.Equal((done.Status, done.CompletedAt), (kept.Status, kept.CompletedAt));
        Assert.Equal(done.Executions, kept.Executions);
    }

    [Fact]
    public async Task ARunThatStartsRecordsTheOnesLeftUnfinishedAsInterrupted()
    {
        var (_, sales) = await RegisterSalesAsync();
        var left = await RecordRunLeftUnfinishedAsync();

        var run = await Refreshes.RefreshAsync(sales.Id);

        Assert.Equal(DataRefreshStatus.Succeeded, run.Status);
        Assert.Equal(DataRefreshStatus.Interrupted, (await Refreshes.GetRunAsync(left))!.Status);
        Assert.Equal(0, await Refreshes.EndInterruptedRunsAsync());
    }
}
