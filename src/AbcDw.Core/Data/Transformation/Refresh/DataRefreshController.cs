namespace AbcDw;

/// <summary>
/// Refreshes transformations: loads the table of a transformation from its input, publishes
/// the rows, and records what happened. And reads what was recorded: the runs, the executions
/// of a transformation, and how a transformation stands.
/// </summary>
/// <remarks>
/// <para>
/// A transformation is published in one transaction: its load procedure runs, its validation
/// function is asked whether the table breaks a rule, and what the table holds now is
/// recorded, with the execution as succeeded. When any of it fails the transaction is undone,
/// so the table and the record of what it holds are as they were, and the execution is then
/// recorded as failed, with the reason, in a write of its own.
/// </para>
/// <para>
/// A refresh that does not succeed is an outcome that is recorded and returned, not an
/// exception. What is thrown is what stops a refresh from being recorded at all, such as a
/// transformation that is not registered.
/// </para>
/// <para>
/// What a refresh establishes is that the table agrees with what its input returned while it
/// was read. It is no snapshot of several systems at one moment: what an input reads on
/// another server is read when the load runs.
/// </para>
/// </remarks>
public sealed class DataRefreshController(ISqlDbController sql)
{
    /// <summary>
    /// How long the database is given for one statement of a refresh when the caller does not
    /// say. A load is one statement, and one that reads another server can take long.
    /// </summary>
    public static TimeSpan DefaultStatementTimeout { get; } = TimeSpan.FromHours(1);

    /// <summary>How many of the rules a validation function found broken are told of in the reason of a failure.</summary>
    private const int BrokenRulesTold = 5;

    private DataTransformationController Transformations => new(sql);

    // Refreshing

    /// <summary>
    /// Refreshes one transformation from what the tables it reads hold now, and returns the
    /// run as it was recorded, which tells whether the rows were published.
    /// </summary>
    /// <param name="transformationId">The transformation to refresh.</param>
    /// <param name="reload">
    /// True to empty the table before it is loaded, in the same transaction, so that it holds
    /// exactly what the input returns and no row that an earlier load left. When the refresh
    /// fails, the rows that were there are there again.
    /// </param>
    /// <param name="statementTimeout">
    /// How long the database is given for one statement of the refresh, or null for
    /// <see cref="DefaultStatementTimeout"/>. A load that takes longer fails.
    /// </param>
    /// <param name="context">Who asked for the refresh and why, which the run records, or null when that is not known.</param>
    /// <param name="cancellationToken">
    /// Stops the refresh. One that was recorded as started is recorded as cancelled, and its
    /// run is returned all the same.
    /// </param>
    /// <exception cref="InvalidOperationException">The transformation is not registered.</exception>
    /// <exception cref="DatabaseNotSetUpException">The tables that record transformations and their runs do not exist.</exception>
    /// <remarks>
    /// <para>
    /// A transformation that no longer agrees with the database, as
    /// <see cref="DataTransformationController.GetProblemsAsync"/> tells, is not loaded: its
    /// execution fails and says what was found.
    /// </para>
    /// <para>
    /// The rows are not published, and the table is left as it was, when the load refuses
    /// them, when the database refuses a value, when the validation function returns a rule
    /// that is broken, when a statement takes longer than it is given, and when the refresh
    /// is cancelled.
    /// </para>
    /// </remarks>
    public async Task<DataRefreshRun> RefreshAsync(
        string transformationId,
        bool reload = false,
        TimeSpan? statementTimeout = null,
        SqlContext? context = null,
        CancellationToken cancellationToken = default)
    {
        var transformation = await Transformations.GetAsync(transformationId, context, cancellationToken)
            ?? throw new InvalidOperationException($"Transformation '{transformationId}' is not registered.");

        var startedAt = DateTimeOffset.UtcNow;
        var runId = Guid.CreateVersion7(startedAt);
        var execution = new DataRefreshExecution(
            Guid.CreateVersion7(startedAt),
            runId,
            transformation.Id,
            Position: 0,
            Requested: true,
            transformation.Revision,
            DataRefreshStatus.Running,
            startedAt,
            CompletedAt: null,
            Reason: null,
            RowsRead: null,
            RowsAdded: null,
            RowsChanged: null);
        var run = new DataRefreshRun(
            runId,
            DataRefreshScope.One,
            reload,
            context?.User,
            context?.Comment,
            DataRefreshStatus.Running,
            startedAt,
            CompletedAt: null,
            [execution]);
        await sql.ExecuteAsync(new BatchCommand([.. DataRefreshRegistry.Start(run)]), context, cancellationToken);

        // The run is recorded as started, so it is recorded as ended whatever happens next,
        // also when it was cancelled.
        var (status, reason) = await PublishAsync(
            transformation, execution.Id, reload, statementTimeout ?? DefaultStatementTimeout, context, cancellationToken);
        if (status is not DataRefreshStatus.Succeeded)
        {
            await sql.ExecuteAsync(
                DataRefreshRegistry.Finish(execution.Id, status, DateTimeOffset.UtcNow, reason, counts: null),
                context,
                CancellationToken.None);
        }

        // The run ends as its execution did, which is read back: when the connection is lost
        // as the rows are published, they can be published without this having been told.
        var recorded = await ReadAllAsync(
            DataRefreshRegistry.Executions, DataRefreshRegistry.IdIs(execution.Id), [], context, CancellationToken.None);
        await sql.ExecuteAsync(
            DataRefreshRegistry.FinishRun(runId, DataRefreshRegistry.ToExecution(recorded[0]).Status, DateTimeOffset.UtcNow),
            context,
            CancellationToken.None);
        return (await GetRunAsync(runId, context, CancellationToken.None))!;
    }

    /// <summary>
    /// Publishes one transformation in a transaction of its own, and says how that ended. An
    /// execution that succeeded has been recorded as such in that transaction; one that did
    /// not has yet to be.
    /// </summary>
    private async Task<(DataRefreshStatus Status, string? Reason)> PublishAsync(
        DataTransformation transformation,
        Guid executionId,
        bool reload,
        TimeSpan statementTimeout,
        SqlContext? context,
        CancellationToken cancellationToken)
    {
        try
        {
            var problems = await Transformations.GetProblemsAsync(transformation.Id, context, cancellationToken);
            if (problems.Count > 0)
            {
                return (
                    DataRefreshStatus.Failed,
                    $"It no longer agrees with what is registered, so it was not refreshed. {string.Join(" ", problems)}");
            }

            var objects = new DataTransformationInternalDefinition(transformation, sql.Dialect);
            var table = objects.OutputTable.Name;

            // Disposing the batch without committing it undoes everything it did.
            await using var batch = await sql.BeginBatchAsync(context, statementTimeout, cancellationToken);
            if (reload)
            {
                await batch.ExecuteAsync(new DeleteRowsCommand(table) { AllRows = true }, cancellationToken);
            }

            await batch.ExecuteAsync(new ExecuteProcedureCommand(objects.LoadProcedure.Name), cancellationToken);
            var counts = await batch.QueryAsync(new GetLoadCountsQuery(), cancellationToken);

            var broken = await batch.QueryAsync(
                new GetFunctionRowsQuery(objects.ValidateFunction.Name, BrokenRulesTold), cancellationToken);
            if (broken.TotalRowCount > 0)
            {
                return (DataRefreshStatus.Failed, DescribeBrokenRules(broken));
            }

            var held = await batch.QueryAsync(
                new GetRowsQuery(table, 1) { Columns = [transformation.IdColumns[0]] }, cancellationToken);
            var publishedAt = DateTimeOffset.UtcNow;
            await batch.ExecuteAsync(
                DataRefreshRegistry.Publish(new DataTransformationPublication(
                    transformation.Id, transformation.Revision, executionId, publishedAt, held.TotalRowCount)),
                cancellationToken);
            await batch.ExecuteAsync(
                DataRefreshRegistry.Finish(executionId, DataRefreshStatus.Succeeded, publishedAt, reason: null, counts),
                cancellationToken);
            await batch.CommitAsync(cancellationToken);
            return (DataRefreshStatus.Succeeded, null);
        }
        catch (Exception) when (cancellationToken.IsCancellationRequested)
        {
            // Engines report a statement that was stopped in ways of their own.
            return (DataRefreshStatus.Cancelled, "It was cancelled before its rows were published.");
        }
        catch (SqlLoadException refused)
        {
            return (DataRefreshStatus.Failed, $"Its input was refused. {refused.Message}");
        }
        catch (Exception failure)
        {
            // Whatever stopped it is why it failed. Nothing is passed on, so that the run is
            // always brought to an end.
            return (DataRefreshStatus.Failed, failure.Message);
        }
    }

    /// <summary>What a validation function found, in words: how many rules are broken, and the first of them.</summary>
    private static string DescribeBrokenRules(SqlRowSet broken)
    {
        int Index(int column) => broken.Columns
            .Select((each, index) => (each, index))
            .First(pair => pair.each.Name == DataTransformationInternalDefinition.ValidationColumns[column].Name)
            .index;
        var (rule, message, rowCount) = (Index(0), Index(1), Index(2));

        var told = broken.Rows.Select(row =>
            $"{row[rule]}: {row[message]}" +
            (row[rowCount] is long rows ? $" ({(rows == 1 ? "1 row" : $"{rows} rows")})" : ""));
        var more = broken.TotalRowCount - broken.Rows.Count;
        return
            $"Its validation function found {(broken.TotalRowCount == 1 ? "1 broken rule" : $"{broken.TotalRowCount} broken rules")}, " +
            $"so nothing was published. {string.Join("; ", told)}" +
            (more > 0 ? $"; and {more} more." : "");
    }

    // Reading what was recorded

    /// <summary>Reads a run with its executions, or null when there is none of that ID.</summary>
    public async Task<DataRefreshRun?> GetRunAsync(
        Guid id, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        await DataRefreshRegistry.RequireAsync(sql, context, cancellationToken);
        var rows = await ReadAllAsync(DataRefreshRegistry.Runs, DataRefreshRegistry.IdIs(id), [], context, cancellationToken);
        return rows.Count == 0 ? null : await ToRunAsync(rows[0], context, cancellationToken);
    }

    /// <summary>Reads one page of the runs, the newest first, each with its executions.</summary>
    /// <param name="limit">The most runs to return, from 1 to <see cref="GetRowsQuery.MaxLimit"/>.</param>
    /// <param name="offset">How many runs to skip before the first one returned.</param>
    /// <param name="context">Who is reading and why, or null when that is not known.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    public async Task<DataRefreshPage<DataRefreshRun>> ListRunsAsync(
        int limit, int offset = 0, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        await DataRefreshRegistry.RequireAsync(sql, context, cancellationToken);
        var page = await sql.QueryAsync(
            new GetRowsQuery(DataRefreshRegistry.Runs, limit, offset) { Sorts = DataRefreshRegistry.NewestFirst },
            context,
            cancellationToken);

        var runs = new List<DataRefreshRun>();
        foreach (var values in page.Rows)
        {
            runs.Add(await ToRunAsync(new RegistryRow(page.Columns, values), context, cancellationToken));
        }

        return new DataRefreshPage<DataRefreshRun>(runs, page.TotalRowCount);
    }

    /// <summary>
    /// Reads one page of the executions of a registered transformation, the newest first:
    /// what refreshing it did, whether or not it succeeded.
    /// </summary>
    /// <param name="transformationId">The transformation.</param>
    /// <param name="limit">The most executions to return, from 1 to <see cref="GetRowsQuery.MaxLimit"/>.</param>
    /// <param name="offset">How many executions to skip before the first one returned.</param>
    /// <param name="context">Who is reading and why, or null when that is not known.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <exception cref="InvalidOperationException">The transformation is not registered.</exception>
    /// <remarks>
    /// What a transformation of the same ID did before it was removed is not among them. It
    /// stays with the runs it was part of.
    /// </remarks>
    public async Task<DataRefreshPage<DataRefreshExecution>> ListExecutionsAsync(
        string transformationId,
        int limit,
        int offset = 0,
        SqlContext? context = null,
        CancellationToken cancellationToken = default)
    {
        var registeredAt = await RequireRegisteredAsync(transformationId, context, cancellationToken);
        var page = await sql.QueryAsync(
            new GetRowsQuery(DataRefreshRegistry.Executions, limit, offset)
            {
                Filters = DataRefreshRegistry.OfTransformationSince(transformationId, registeredAt),
                Sorts = DataRefreshRegistry.NewestFirst,
            },
            context,
            cancellationToken);
        return new DataRefreshPage<DataRefreshExecution>(
            page.Rows.Select(values => DataRefreshRegistry.ToExecution(new RegistryRow(page.Columns, values))).ToArray(),
            page.TotalRowCount);
    }

    /// <summary>
    /// Reads how a registered transformation stands: what its table holds, and its latest
    /// execution.
    /// </summary>
    /// <exception cref="InvalidOperationException">The transformation is not registered.</exception>
    public async Task<DataTransformationState> GetStateAsync(
        string transformationId, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        var latest = await ListExecutionsAsync(transformationId, 1, 0, context, cancellationToken);
        var publications = await ReadAllAsync(
            DataRefreshRegistry.Publications,
            DataRefreshRegistry.OfTransformation(transformationId),
            [],
            context,
            cancellationToken);
        return new DataTransformationState(
            publications.Count == 0 ? null : DataRefreshRegistry.ToPublication(publications[0]),
            latest.Items.Count == 0 ? null : latest.Items[0]);
    }

    // Helpers

    /// <summary>The run a row of the run table records, with its executions, which are read for it.</summary>
    private async Task<DataRefreshRun> ToRunAsync(RegistryRow run, SqlContext? context, CancellationToken cancellationToken) =>
        DataRefreshRegistry.ToRun(
            run,
            await ReadAllAsync(
                DataRefreshRegistry.Executions,
                DataRefreshRegistry.OfRun(DataRefreshRegistry.RunIdOf(run)),
                DataRefreshRegistry.RunOrder,
                context,
                cancellationToken));

    /// <summary>Checks that a transformation is registered, and returns when it was.</summary>
    private async Task<DateTimeOffset> RequireRegisteredAsync(
        string transformationId, SqlContext? context, CancellationToken cancellationToken)
    {
        DataTransformation.CheckId(transformationId);
        await DataTransformationRegistry.RequireAsync(sql, context, cancellationToken);
        await DataRefreshRegistry.RequireAsync(sql, context, cancellationToken);
        var rows = await ReadAllAsync(
            DataTransformationRegistry.Transformations,
            DataTransformationRegistry.TransformationIs(transformationId),
            [],
            context,
            cancellationToken);
        return rows.Count == 0
            ? throw new InvalidOperationException($"Transformation '{transformationId}' is not registered.")
            : DataTransformationRegistry.RegisteredAt(rows[0]);
    }

    private Task<List<RegistryRow>> ReadAllAsync(
        SqlObjectName table,
        IReadOnlyList<SqlFilter> filters,
        IReadOnlyList<SqlSort> sorts,
        SqlContext? context,
        CancellationToken cancellationToken) =>
        RegistryRow.ReadAllAsync(sql, table, filters, sorts, context, cancellationToken);
}
