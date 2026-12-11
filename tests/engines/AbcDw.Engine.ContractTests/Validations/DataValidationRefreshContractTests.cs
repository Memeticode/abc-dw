using Xunit;

namespace AbcDw.Engine.ContractTests;

/// <summary>
/// Validations and refreshing: a refresh checks the validations of each transformation once
/// it has published its rows, records how they went, and is stopped by none of them.
/// </summary>
/// <remarks>
/// A transformation is given a validation when it is registered, and what a refresh makes of
/// that one is in <see cref="DataValidationAggregateContractTests"/>. The transformations
/// whose validations are counted here have it removed first, so that the counts are of the
/// validations a test adds. Its number stays taken: the first one a test adds is number 2.
/// </remarks>
public abstract class DataValidationRefreshContractTests(SqlEngineFixture engine) : RefreshContractTests(engine)
{
    private const DataValidationSeverity Warning = DataValidationSeverity.Warning;

    private DataValidationController Validations => new(Controller);

    private static DataValidationSubject SubjectOf(DataTransformation transformation) =>
        DataValidationSubject.Transformation(transformation.Id);

    /// <summary>A validation of a sales transformation that returns every column of the rows a condition picks.</summary>
    private DataValidation Failing(
        DataTransformation sales, string where, DataValidationSeverity severity = DataValidationSeverity.Error) => new()
    {
        Subject = SubjectOf(sales),
        Name = $"No order where {where}",
        Severity = severity,
        Sql = $"SELECT * FROM {Published(sales)} WHERE {where}",
    };

    /// <summary>Removes the validation a transformation was given when it was registered.</summary>
    private Task RemoveGivenAsync(DataTransformation transformation) => Validations.RemoveAsync(SubjectOf(transformation), 1);

    /// <summary>What an execution says of the validations: how many there were, and how many of each severity did not pass.</summary>
    private static (int?, int?, int?) ValidationsOf(DataRefreshExecution execution) =>
        (execution.Validations, execution.ValidationWarnings, execution.ValidationErrors);

    /// <summary>
    /// A sales transformation with three validations: an order without an amount, which there
    /// is one of, as an error, an order over 15, which there is one of, as a warning, and an
    /// order with a negative amount, which there is none of.
    /// </summary>
    private async Task<(Orders Orders, DataTransformation Sales)> RegisterSalesWithValidationsAsync()
    {
        var (orders, sales) = await RegisterSalesAsync();
        await RemoveGivenAsync(sales);
        await Validations.AddAsync(Failing(sales, "amount IS NULL"));
        await Validations.AddAsync(Failing(sales, "amount > 15", Warning));
        await Validations.AddAsync(Failing(sales, "amount < 0"));
        return (orders, sales);
    }

    [Fact]
    public async Task ARefreshChecksTheValidationsOfWhatItPublishesAndRecordsHowTheyWent()
    {
        var (_, sales) = await RegisterSalesWithValidationsAsync();
        var subject = SubjectOf(sales);
        var before = await Validations.GetSummaryAsync(subject);

        var run = await Refreshes.RefreshAsync(sales.Id, context: new SqlContext { User = "ada" });

        // Nothing was known of them until the rows were there to look at.
        Assert.Equal(new DataValidationSummary(Total: 3, Passed: 0, Warnings: 0, Errors: 0, NotChecked: 3), before);

        // The rows are published and the execution succeeded, whatever the validations found.
        var execution = ExecutionOf(run);
        Assert.Equal((DataRefreshStatus.Succeeded, DataRefreshStatus.Succeeded), (run.Status, execution.Status));
        Assert.Null(execution.Reason);
        Assert.Equal(3, (await PublishedAsync(sales)).Length);
        Assert.Equal((3, 1, 1), ValidationsOf(execution));
        Assert.Equal(DataValidationStatus.Invalid, execution.ValidationStatus);

        // Each validation was checked for that execution, in the order of their numbers.
        var checks = await Validations.ListChecksOfExecutionAsync(execution.Id);
        Assert.Equal([2, 3, 4], checks.Select(check => check.Number));
        Assert.Equal(
            [DataValidationOutcome.Failed, DataValidationOutcome.Failed, DataValidationOutcome.Passed],
            checks.Select(check => check.Outcome));
        Assert.Equal(new long?[] { 1, 1, 0 }, checks.Select(check => check.FailingRows).ToArray());
        Assert.Equal(
            [DataValidationSeverity.Error, Warning, DataValidationSeverity.Error], checks.Select(check => check.Severity));
        Assert.All(checks, check =>
        {
            Assert.Equal((subject, 1), (check.Subject, check.Revision));
            Assert.Equal(execution.Id, check.ExecutionId);
            Assert.Equal("ada", check.CheckedBy);
            Assert.InRange(check.CheckedAt, execution.CompletedAt!.Value, run.CompletedAt!.Value);
        });

        // What was found is how each validation stands, and how the transformation does.
        var listed = await Validations.ListAsync(subject);
        Assert.Equal(checks.Select(check => check.Id), listed.Select(each => each.Check!.Id));
        var summary = await Validations.GetSummaryAsync(subject);
        Assert.Equal(new DataValidationSummary(Total: 3, Passed: 1, Warnings: 1, Errors: 1, NotChecked: 0), summary);
        Assert.Equal(DataValidationStatus.Invalid, summary.Status);

        // The execution says the same wherever it is read.
        Assert.Equal(execution, (await Refreshes.GetStateAsync(sales.Id)).LatestExecution);
        Assert.Equal(execution, ExecutionOf((await Refreshes.GetRunAsync(run.Id))!));
        Assert.Equal(execution, Assert.Single((await Refreshes.ListExecutionsAsync(sales.Id, 10)).Items));
    }

    [Fact]
    public async Task TheNextRefreshLooksAgainAndEveryCheckStaysOnRecord()
    {
        var (orders, sales) = await RegisterSalesWithValidationsAsync();
        var subject = SubjectOf(sales);
        var first = ExecutionOf(await Refreshes.RefreshAsync(sales.Id));

        // The outside system puts its orders right, and one row is still over 15.
        await SetAmountAsync(orders, 3, 5m);
        var second = ExecutionOf(await Refreshes.RefreshAsync(sales.Id));
        await SetAmountAsync(orders, 2, 12m);
        var third = ExecutionOf(await Refreshes.RefreshAsync(sales.Id));

        Assert.Equal((3, 1, 1), ValidationsOf(first));
        Assert.Equal((3, 1, 0), ValidationsOf(second));
        Assert.Equal((3, 0, 0), ValidationsOf(third));
        Assert.Equal(
            [DataValidationStatus.Invalid, DataValidationStatus.Warnings, DataValidationStatus.Healthy],
            new[] { first, second, third }.Select(execution => execution.ValidationStatus));
        Assert.Equal(DataValidationStatus.Healthy, (await Validations.GetSummaryAsync(subject)).Status);

        // What each run found stays with it, also once a later run found otherwise.
        Assert.Equal(
            [DataValidationOutcome.Failed, DataValidationOutcome.Failed, DataValidationOutcome.Passed],
            (await Validations.ListChecksOfExecutionAsync(first.Id)).Select(check => check.Outcome));
        var ofTheFirst = await Validations.ListChecksAsync(subject, 2, 10);
        Assert.Equal(3, ofTheFirst.TotalCount);
        Assert.Equal([third.Id, second.Id, first.Id], ofTheFirst.Items.Select(check => check.ExecutionId!.Value));
        Assert.Equal(
            [DataValidationOutcome.Passed, DataValidationOutcome.Passed, DataValidationOutcome.Failed],
            ofTheFirst.Items.Select(check => check.Outcome));
    }

    [Fact]
    public async Task AValidationThatFailsStopsNeitherItsTransformationNorTheOnesThatReadIt()
    {
        var (_, sales) = await RegisterSalesWithValidationsAsync();
        var activity = await RegisterActivityAsync(sales);
        await Validations.AddAsync(new DataValidation
        {
            Subject = SubjectOf(activity),
            Name = "No customer without a total",
            Sql = $"SELECT customer, total FROM {Published(activity)} WHERE total IS NULL",
        });

        var run = await Refreshes.RefreshAsync(activity.Id, withUpstream: true);

        Assert.Equal(DataRefreshStatus.Succeeded, run.Status);
        Assert.Equal([sales.Id, activity.Id], run.Executions.Select(execution => execution.TransformationId));
        Assert.All(run.Executions, execution => Assert.Equal(DataRefreshStatus.Succeeded, execution.Status));
        Assert.Equal((3, 1, 1), ValidationsOf(run.Executions[0]));

        // The second has the validation it was given beside the one that was added, and both pass.
        Assert.Equal((2, 0, 0), ValidationsOf(run.Executions[1]));
        Assert.Equal(DataValidationStatus.Healthy, run.Executions[1].ValidationStatus);
        Assert.Equal(2, (await RowsAsync(TableOf(activity), "customer")).Length);

        // The validations of the first were checked before the second was loaded.
        var upstream = await Validations.ListChecksOfExecutionAsync(run.Executions[0].Id);
        Assert.All(upstream, check => Assert.True(check.CheckedAt <= run.Executions[1].StartedAt!.Value));
    }

    [Fact]
    public async Task ATransformationWithoutValidationsRecordsThatItHasNone()
    {
        var (_, sales) = await RegisterSalesAsync();
        await RemoveGivenAsync(sales);

        var execution = ExecutionOf(await Refreshes.RefreshAsync(sales.Id));

        Assert.Equal((0, 0, 0), ValidationsOf(execution));
        Assert.Null(execution.ValidationStatus);
        Assert.Empty(await Validations.ListChecksOfExecutionAsync(execution.Id));
        Assert.Equal(DataValidationSummary.None, await Validations.GetSummaryAsync(SubjectOf(sales)));
    }

    [Fact]
    public async Task ARefreshThatPublishesNothingChecksNothingAndWhatWasFoundStillHolds()
    {
        var (orders, sales) = await RegisterSalesThatNeedAnAmountAsync();
        var subject = SubjectOf(sales);
        await RemoveGivenAsync(sales);
        await Validations.AddAsync(Failing(sales, "amount > 15", Warning));
        var published = ExecutionOf(await Refreshes.RefreshAsync(sales.Id));
        var found = (await Validations.GetAsync(subject, 2))!.Check!;

        // An order without an amount is refused by the table, so nothing is published.
        await SetAmountAsync(orders, 2, null);
        var failed = ExecutionOf(await Refreshes.RefreshAsync(sales.Id));

        Assert.Equal((1, 1, 0), ValidationsOf(published));
        Assert.Equal(2, found.FailingRows);
        Assert.Equal(DataRefreshStatus.Failed, failed.Status);
        Assert.Equal((null, null, null), ValidationsOf(failed));
        Assert.Null(failed.ValidationStatus);
        Assert.Empty(await Validations.ListChecksOfExecutionAsync(failed.Id));

        // The table holds what it held, so what was found of it is as it was.
        Assert.Equal(found.Id, (await Validations.GetAsync(subject, 2))!.Check!.Id);
        Assert.Equal(DataValidationStatus.Warnings, (await Validations.GetSummaryAsync(subject)).Status);
    }

    [Fact]
    public async Task AValidationThatCannotBeCountedDoesNotFailTheRun()
    {
        var (_, sales) = await RegisterSalesAsync();
        var subject = SubjectOf(sales);
        await RemoveGivenAsync(sales);
        await Validations.AddAsync(Failing(sales, "amount < 0"));
        await Validations.AddAsync(Failing(sales, "amount > 15", Warning));
        await Controller.ExecuteAsync(new DropObjectCommand(
            DataValidationView.NameOf(subject, DataValidationLevel.Row, 3), SqlObjectKind.View));

        var run = await Refreshes.RefreshAsync(sales.Id);

        var execution = ExecutionOf(run);
        Assert.Equal(DataRefreshStatus.Succeeded, run.Status);
        Assert.Equal(3, (await PublishedAsync(sales)).Length);
        Assert.Equal((2, 1, 0), ValidationsOf(execution));
        Assert.Equal(DataValidationStatus.Warnings, execution.ValidationStatus);

        var checks = await Validations.ListChecksOfExecutionAsync(execution.Id);
        Assert.Equal([DataValidationOutcome.Passed, DataValidationOutcome.Broken], checks.Select(check => check.Outcome));
        Assert.Null(checks[1].FailingRows);
        Assert.False(string.IsNullOrWhiteSpace(checks[1].Reason));
    }

    [Fact]
    public async Task AValidationThatWasChangedOrRemovedIsCheckedAsItIsWhenTheRowsArePublished()
    {
        var (_, sales) = await RegisterSalesWithValidationsAsync();
        var subject = SubjectOf(sales);
        await Refreshes.RefreshAsync(sales.Id);
        var second = (await Validations.GetAsync(subject, 3))!.Validation;

        await Validations.RemoveAsync(subject, 2);
        await Validations.ChangeAsync(new DataValidation
        {
            Subject = subject,
            Number = 3,
            Severity = DataValidationSeverity.Error,
            Name = second.Name,
            Sql = $"SELECT * FROM {Published(sales)} WHERE amount > 100",
        });
        var execution = ExecutionOf(await Refreshes.RefreshAsync(sales.Id));

        Assert.Equal((2, 0, 0), ValidationsOf(execution));
        var checks = await Validations.ListChecksOfExecutionAsync(execution.Id);
        Assert.Equal([(3, 2), (4, 1)], checks.Select(check => (check.Number, check.Revision)));
        Assert.Equal(DataValidationStatus.Healthy, (await Validations.GetSummaryAsync(subject)).Status);
    }

    [Fact]
    public async Task WhileARefreshRunsNothingAboutAValidationChangesAndNoCheckIsAskedFor()
    {
        var (_, sales) = await RegisterSalesAsync();
        var subject = SubjectOf(sales);
        await RemoveGivenAsync(sales);
        var added = await Validations.AddAsync(Failing(sales, "amount IS NULL"));
        const string busy =
            "A refresh is running. No validation can be added, changed, removed, or checked on request until it has ended.";

        SqlBatchException adding;
        SqlBatchException changing;
        SqlBatchException removing;
        InvalidOperationException checking;
        InvalidOperationException checkingAll;
        SqlBatchPreview preview;
        IReadOnlyList<DataValidationState> listed;

        // What a run holds for as long as it lasts.
        await using (var held = await Controller.TryLockAsync("abcdw_refresh"))
        {
            Assert.NotNull(held);
            adding = await Assert.ThrowsAsync<SqlBatchException>(() => Validations.AddAsync(Failing(sales, "amount > 15")));
            changing = await Assert.ThrowsAsync<SqlBatchException>(() => Validations.ChangeAsync(added));
            removing = await Assert.ThrowsAsync<SqlBatchException>(() => Validations.RemoveAsync(subject, 2));
            checking = await Assert.ThrowsAsync<InvalidOperationException>(() => Validations.CheckAsync(subject, 2));
            checkingAll = await Assert.ThrowsAsync<InvalidOperationException>(() => Validations.CheckAllAsync(subject));
            preview = await Controller.QueryAsync(
                new PreviewBatchQuery((await Validations.PlanAddAsync(Failing(sales, "amount > 15"))).Commands.Commands));
            listed = await Validations.ListAsync(subject);
        }

        Assert.Equal((busy, 0), (adding.Failure.Reason, adding.Failure.CommandIndex));
        Assert.Equal((busy, 0), (changing.Failure.Reason, changing.Failure.CommandIndex));
        Assert.Equal((busy, 0), (removing.Failure.Reason, removing.Failure.CommandIndex));
        Assert.Equal(busy, checking.Message);
        Assert.Equal(busy, checkingAll.Message);
        Assert.False(preview.WouldSucceed);
        Assert.Equal(busy, preview.Failure!.Reason);

        // Reading is not held up, and nothing was done: one validation, not checked.
        Assert.Null(Assert.Single(listed).Check);
        Assert.Empty((await Validations.ListChecksAsync(subject, 2, 10)).Items);

        // Once the run has ended, what was refused can be done.
        Assert.Equal(DataValidationOutcome.Passed, (await Validations.CheckAsync(subject, 2)).Outcome);
        Assert.Equal(3, (await Validations.AddAsync(Failing(sales, "amount > 15"))).Number);
        await Validations.RemoveAsync(subject, 2);
    }

    // A run that is stopped while it checks validations

    /// <summary>
    /// A sales transformation with three validations, the second of which also reads the table
    /// of another transformation, and a transformation that reads the sales.
    /// </summary>
    /// <remarks>
    /// The first validation finds nothing. The second finds every order, since the other table
    /// is empty, and is an error. The third finds the one order over 15, and is a warning.
    /// </remarks>
    private async Task<(DataTransformation Sales, DataTransformation Other, DataTransformation Activity)> RegisterSalesWhoseSecondValidationReadsAnotherTableAsync()
    {
        var orders = await CreateOrdersAsync();
        var (sales, other) = (Sales(orders), Sales(orders));
        await Transformations.RegisterAsync(sales);
        await Transformations.RegisterAsync(other);
        var activity = await RegisterActivityAsync(sales);
        await RemoveGivenAsync(sales);
        await Validations.AddAsync(Failing(sales, "amount < 0"));
        await Validations.AddAsync(new DataValidation
        {
            Subject = SubjectOf(sales),
            Name = "Every order is in the other table too",
            Sql =
                $"SELECT s.order_id FROM {Published(sales)} s " +
                $"LEFT JOIN {Published(other)} o ON o.order_id = s.order_id WHERE o.order_id IS NULL",
        });
        await Validations.AddAsync(Failing(sales, "amount > 15", Warning));
        return (sales, other, activity);
    }

    /// <summary>
    /// Holds up the check of every validation that reads the table of a transformation: gives
    /// the table a column, in a batch that is left open, so that nothing can read the table
    /// until the batch ends. Disposing the batch undoes the column and lets the check go on.
    /// </summary>
    private async Task<ISqlBatch> HoldUpChecksThatReadAsync(DataTransformation transformation)
    {
        var batch = await Controller.BeginBatchAsync();
        try
        {
            await batch.ExecuteAsync(
                new AlterTableCommand(TableOf(transformation)) { AddColumns = [Column("held_up", SqlDataKind.Int32)] });
            return batch;
        }
        catch
        {
            await batch.DisposeAsync();
            throw;
        }
    }

    /// <summary>
    /// Waits until the newest run has published the rows of a transformation and made a number
    /// of the checks that follow, and returns the run as it is recorded then.
    /// </summary>
    private async Task<DataRefreshRun> WaitUntilCheckedAsync(DataTransformation transformation, int checks)
    {
        for (var attempt = 0; attempt < 600; attempt++)
        {
            var newest = (await Refreshes.ListRunsAsync(1)).Items.FirstOrDefault();
            var execution = newest?.Executions.FirstOrDefault(each => each.TransformationId == transformation.Id);
            if (execution is { Status: DataRefreshStatus.Succeeded }
                && (await Validations.ListChecksOfExecutionAsync(execution.Id)).Count >= checks)
            {
                return newest!;
            }

            await Task.Delay(50);
        }

        throw new TimeoutException($"No run got as far as checking the validations of '{transformation.Id}'.");
    }

    [Fact]
    public async Task ARunThatIsCancelledWhileItChecksValidationsKeepsWhatItPublishedAndChecksNoMore()
    {
        var (sales, other, activity) = await RegisterSalesWhoseSecondValidationReadsAnotherTableAsync();
        var subject = SubjectOf(sales);
        using var cancel = new CancellationTokenSource();

        DataRefreshRun seen;
        DataRefreshRun run;
        var held = await HoldUpChecksThatReadAsync(other);
        var refresh = Refreshes.RefreshAsync(activity.Id, withUpstream: true, cancellationToken: cancel.Token);
        try
        {
            // The first validation is checked, and the check of the second waits for the other table.
            seen = await WaitUntilCheckedAsync(sales, checks: 1);
        }
        finally
        {
            cancel.Cancel();
            run = await refresh;
            await held.DisposeAsync();
        }

        // While its validations are checked, the transformation has succeeded and the next one waits.
        Assert.Equal(DataRefreshStatus.Running, seen.Status);
        Assert.Equal(
            [(sales.Id, DataRefreshStatus.Succeeded), (activity.Id, DataRefreshStatus.Pending)],
            seen.Executions.Select(execution => (execution.TransformationId, execution.Status)));
        Assert.Equal((null, null, null), ValidationsOf(seen.Executions[0]));

        // The rows that were published stay published, and nothing that had yet to start is started.
        Assert.Equal(DataRefreshStatus.Cancelled, run.Status);
        Assert.Equal(
            [DataRefreshStatus.Succeeded, DataRefreshStatus.Cancelled], run.Executions.Select(execution => execution.Status));
        Assert.Equal([null, "The run was cancelled before its turn came."], run.Executions.Select(execution => execution.Reason));
        var execution = run.Executions[0];
        Assert.Equal((0L, 3L, false), Table(execution));
        Assert.Equal(3, (await PublishedAsync(sales)).Length);
        Assert.Equal(execution.Id, (await Refreshes.GetStateAsync(sales.Id)).Publication!.ExecutionId);
        Assert.Empty(await RowsAsync(TableOf(activity), "customer"));

        // Not every validation was checked, so the execution says nothing of how they went.
        Assert.Equal((null, null, null), ValidationsOf(execution));
        Assert.Null(execution.ValidationStatus);

        // The check that was made stays. The one that was stopped and the one whose turn had
        // not come were not made, and what was found before the rows were published no longer holds.
        var made = Assert.Single(await Validations.ListChecksOfExecutionAsync(execution.Id));
        Assert.Equal((2, DataValidationOutcome.Passed), (made.Number, made.Outcome));
        var listed = await Validations.ListAsync(subject);
        Assert.Equal(made.Id, listed[0].Check!.Id);
        Assert.Null(listed[1].Check);
        Assert.Null(listed[2].Check);
        var summary = await Validations.GetSummaryAsync(subject);
        Assert.Equal(new DataValidationSummary(Total: 3, Passed: 1, Warnings: 0, Errors: 0, NotChecked: 2), summary);
        Assert.Null(summary.Status);

        // What held the check up left nothing behind, and the rest can be checked on request.
        Assert.Equal(
            ["order_id", "customer", "amount"],
            ColumnNames((await Controller.QueryAsync(new GetTableQuery(TableOf(other))))!.Columns));
        var checkedSince = await Validations.CheckAllAsync(subject);
        Assert.Equal(new DataValidationSummary(Total: 3, Passed: 1, Warnings: 1, Errors: 1, NotChecked: 0), checkedSince);
        Assert.Equal(DataValidationStatus.Invalid, checkedSince.Status);

        // The run that was cancelled is in nobody's way: the next one checks them all.
        var next = await Refreshes.RefreshAsync(activity.Id, withUpstream: true);
        Assert.Equal(DataRefreshStatus.Succeeded, next.Status);
        Assert.Equal((3, 1, 1), ValidationsOf(next.Executions[0]));
        Assert.Equal(2, (await RowsAsync(TableOf(activity), "customer")).Length);
    }

    [Fact]
    public async Task ARunThatIsAskedToStopWhileItChecksTheValidationsOfItsLastTransformationHasPublishedEverything()
    {
        var (sales, other, _) = await RegisterSalesWhoseSecondValidationReadsAnotherTableAsync();
        var subject = SubjectOf(sales);

        // Whoever asks has nothing of the run but its ID: another host, or a command line.
        var elsewhere = new DataRefreshController(Controller);
        DataRefreshRun? asked;
        DataRefreshRun run;
        var held = await HoldUpChecksThatReadAsync(other);
        var refresh = Refreshes.RefreshAsync(sales.Id);
        try
        {
            var going = await WaitUntilCheckedAsync(sales, checks: 1);
            asked = await elsewhere.RequestCancelAsync(going.Id, new SqlContext { User = "grace" });
            run = await refresh;
        }
        finally
        {
            await held.DisposeAsync();
            await refresh;
        }

        // The request came while the run was running, and the run stopped checking when it saw it.
        Assert.Equal(DataRefreshStatus.Running, asked!.Status);
        Assert.NotNull(asked.CancelRequestedAt);
        Assert.Equal(asked.CancelRequestedAt, run.CancelRequestedAt);

        // Everything the run was to publish was published by then, so it succeeded. What it
        // was stopped at is told by its execution, which says nothing of the validations.
        Assert.Equal(DataRefreshStatus.Succeeded, run.Status);
        var execution = ExecutionOf(run);
        Assert.Equal(DataRefreshStatus.Succeeded, execution.Status);
        Assert.Equal((0L, 3L, false), Table(execution));
        Assert.Equal((null, null, null), ValidationsOf(execution));
        Assert.Equal([2], (await Validations.ListChecksOfExecutionAsync(execution.Id)).Select(check => check.Number));
        Assert.Equal(
            new DataValidationSummary(Total: 3, Passed: 1, Warnings: 0, Errors: 0, NotChecked: 2),
            await Validations.GetSummaryAsync(subject));

        // A refresh that is left to end checks every one of them.
        var next = ExecutionOf(await Refreshes.RefreshAsync(sales.Id));
        Assert.Equal((3, 1, 1), ValidationsOf(next));
        Assert.Equal(DataValidationStatus.Invalid, next.ValidationStatus);
    }
}
