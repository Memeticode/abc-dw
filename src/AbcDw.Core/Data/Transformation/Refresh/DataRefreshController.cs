namespace AbcDw;

/// <summary>
/// Refreshes transformations: loads the table of each from its input, publishes the rows, and
/// records what happened. And reads what was recorded: the runs, the executions of a
/// transformation, and how a transformation stands.
/// </summary>
/// <remarks>
/// <para>
/// A run refreshes one transformation, several that were chosen, either of those with every
/// transformation they read, or all of them, one after another in the order of
/// <see cref="DataTransformationGraph.GetOrder()"/>. A transformation that reads one that did
/// not succeed in the run is skipped, and those that have nothing to do with it are
/// refreshed all the same.
/// </para>
/// <para>
/// A run is asked to refresh incrementally or by a reload, as <see cref="DataRefreshType"/>
/// describes. Incrementally is what a run does that is not told: it reloads every
/// transformation that cannot be refreshed incrementally, so it is a reload for a deployment
/// without incremental SQL, and where there is incremental SQL it is what the SQL is there for.
/// </para>
/// <para>
/// A transformation is published in one transaction: its load procedure runs, and what the
/// table holds now is recorded, with the execution as succeeded. When any of it fails the
/// transaction is undone, so the table and the record of what it holds are as they were, and
/// the execution is then recorded as failed, with the reason, in a write of its own.
/// </para>
/// <para>
/// Once its rows are published, the transformation's validations are checked against them,
/// one after another, and how many there were and how many did not pass is recorded with the
/// execution. A validation that fails stops nothing: the rows stay published, the execution
/// stays succeeded, and the run goes on to the transformations that read the table.
/// </para>
/// <para>
/// The rows of the table are counted in that transaction before anything is
/// loaded, and again when the rows are published. Both counts are recorded with the
/// execution, so the record of a run says what each table held before and after it.
/// </para>
/// <para>
/// A refresh that does not succeed is an outcome that is recorded and returned, not an
/// exception. What is thrown is what stops a run from being recorded at all, such as a
/// transformation that is not registered or another run that is going on.
/// </para>
/// <para>
/// One run runs at a time in a database, whichever host asks for it. A run holds a lock of
/// the database's for as long as it lasts, and registering or removing a transformation
/// shares that lock, so nothing that is registered changes under a run. The database lets
/// the lock go when the host that holds it stops, and the run that was cut short is recorded
/// as interrupted by whoever takes the lock next.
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

    /// <summary>How often a run looks whether a request to cancel it has been recorded.</summary>
    public static TimeSpan CancelCheckInterval { get; } = TimeSpan.FromSeconds(2);

    private DataTransformationController Transformations => new(sql);

    private DataValidationController Validations => new(sql);

    // Refreshing

    /// <summary>
    /// Refreshes one transformation, and returns the run as it was recorded, which tells for
    /// each transformation of it whether its rows were published.
    /// </summary>
    /// <param name="transformationId">The transformation to refresh.</param>
    /// <param name="withUpstream">
    /// False to refresh the transformation alone, from what the tables it reads hold now.
    /// True to refresh, before it, every transformation it reads, directly or through others.
    /// </param>
    /// <param name="withDownstream">
    /// True to refresh, after it, every transformation that reads it, directly or through
    /// others. Each of those is loaded from what the other tables it reads hold at that
    /// moment: what they read beside it is not refreshed unless it is upstream of what was
    /// asked for and that was asked too.
    /// </param>
    /// <param name="type">
    /// How the tables are brought up to date: incrementally, where a transformation can be, or
    /// by a reload. In an incremental run a transformation is reloaded all the same when it has
    /// no incremental SQL, when its table holds no rows, and when the rows its table holds were
    /// not published by its current definition, and its execution says which.
    /// </param>
    /// <param name="statementTimeout">
    /// How long the database is given for one statement of the refresh, or null for
    /// <see cref="DefaultStatementTimeout"/>. A load that takes longer fails.
    /// </param>
    /// <param name="context">Who asked for the refresh and why, which the run records, or null when that is not known.</param>
    /// <param name="cancellationToken">
    /// Stops the run. A run that was recorded as started is returned all the same: the
    /// transformation that was being loaded is recorded as cancelled, with its table as it
    /// was, and so are the ones whose turn had not come.
    /// </param>
    /// <exception cref="ArgumentException">The ID breaks the rules for the ID of a transformation.</exception>
    /// <exception cref="InvalidOperationException">
    /// The transformation is not registered, another run is going on, or a transformation is
    /// being registered or removed at that moment. Nothing is recorded then.
    /// </exception>
    /// <exception cref="DatabaseNotSetUpException">The tables that record transformations and their runs do not exist.</exception>
    /// <remarks>
    /// <para>
    /// A transformation that no longer agrees with the database, as
    /// <see cref="DataTransformationController.GetProblemsAsync"/> tells, is not loaded: its
    /// execution fails and says what was found.
    /// </para>
    /// <para>
    /// The rows of a transformation are not published, and its table is left as it was, when
    /// the load refuses them, when the database refuses a value, when a statement takes longer
    /// than it is given, and when the run is cancelled.
    /// </para>
    /// </remarks>
    public async Task<DataRefreshRun> RefreshAsync(
        string transformationId,
        bool withUpstream = false,
        bool withDownstream = false,
        DataRefreshType type = DataRefreshType.Incremental,
        TimeSpan? statementTimeout = null,
        SqlContext? context = null,
        CancellationToken cancellationToken = default)
    {
        await using var started = await StartAsync(
            transformationId, withUpstream, withDownstream, type, statementTimeout, context, cancellationToken);
        return await started.CompleteAsync(cancellationToken);
    }

    /// <summary>
    /// Starts a refresh of one transformation, as <see cref="RefreshAsync"/> does, and returns
    /// once the run is recorded, with every execution waiting. The caller brings it to its
    /// end with <see cref="StartedDataRefresh.CompleteAsync"/>, and disposes what is returned.
    /// </summary>
    /// <remarks>For a caller that answers before the run has ended, as a host does to a request.</remarks>
    public Task<StartedDataRefresh> StartAsync(
        string transformationId,
        bool withUpstream = false,
        bool withDownstream = false,
        DataRefreshType type = DataRefreshType.Incremental,
        TimeSpan? statementTimeout = null,
        SqlContext? context = null,
        CancellationToken cancellationToken = default)
    {
        DataTransformation.CheckId(transformationId);
        return StartManyAsync(
            [transformationId], withUpstream, withDownstream, type, statementTimeout, context, cancellationToken);
    }

    /// <summary>
    /// Refreshes several transformations that were chosen, each after the ones among them
    /// that it reads, and returns the run as it was recorded.
    /// </summary>
    /// <param name="transformationIds">The transformations to refresh, in any order. One that is named twice is refreshed once.</param>
    /// <param name="withUpstream">
    /// False to refresh the transformations that are named and no others. True to refresh,
    /// before them, every transformation any of them reads, directly or through others.
    /// </param>
    /// <param name="withDownstream">
    /// True to refresh, after them, every transformation that reads any of them, directly or
    /// through others, as for <see cref="RefreshAsync"/>.
    /// </param>
    /// <param name="type">How the tables are brought up to date, as for <see cref="RefreshAsync"/>.</param>
    /// <param name="statementTimeout">How long the database is given for one statement, or null for <see cref="DefaultStatementTimeout"/>.</param>
    /// <param name="context">Who asked for the refresh and why, which the run records, or null when that is not known.</param>
    /// <param name="cancellationToken">Stops the run, as for <see cref="RefreshAsync"/>.</param>
    /// <exception cref="ArgumentException">No transformation is named, or an ID breaks the rules for the ID of a transformation.</exception>
    /// <exception cref="InvalidOperationException">
    /// One of the transformations is not registered, another run is going on, or a
    /// transformation is being registered or removed at that moment. Nothing is recorded then.
    /// </exception>
    /// <exception cref="DatabaseNotSetUpException">The tables that record transformations and their runs do not exist.</exception>
    /// <remarks>
    /// <para>
    /// A transformation that is named and reads another that is not is refreshed from what
    /// that table holds at that moment, unless <paramref name="withUpstream"/> is true.
    /// </para>
    /// <para>
    /// When the transformations that are named, with what they read and what reads them where
    /// that was asked, are several and are every transformation there is, the run is one of
    /// everything: it is recorded as <see cref="DataRefreshScope.All"/>, and covers all like
    /// one that <see cref="RefreshAllAsync"/> starts.
    /// </para>
    /// </remarks>
    public async Task<DataRefreshRun> RefreshManyAsync(
        IReadOnlyList<string> transformationIds,
        bool withUpstream = false,
        bool withDownstream = false,
        DataRefreshType type = DataRefreshType.Incremental,
        TimeSpan? statementTimeout = null,
        SqlContext? context = null,
        CancellationToken cancellationToken = default)
    {
        await using var started = await StartManyAsync(
            transformationIds, withUpstream, withDownstream, type, statementTimeout, context, cancellationToken);
        return await started.CompleteAsync(cancellationToken);
    }

    /// <summary>
    /// Starts a refresh of several transformations, as <see cref="RefreshManyAsync"/> does, and
    /// returns once the run is recorded, with every execution waiting.
    /// </summary>
    public Task<StartedDataRefresh> StartManyAsync(
        IReadOnlyList<string> transformationIds,
        bool withUpstream = false,
        bool withDownstream = false,
        DataRefreshType type = DataRefreshType.Incremental,
        TimeSpan? statementTimeout = null,
        SqlContext? context = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(transformationIds);
        var requested = transformationIds.Distinct(StringComparer.Ordinal).ToArray();
        if (requested.Length == 0)
        {
            throw new ArgumentException("No transformation was named to refresh.");
        }

        foreach (var id in requested)
        {
            DataTransformation.CheckId(id);
        }

        return StartAsync(
            ScopeOf(withUpstream, withDownstream),
            requested,
            type,
            statementTimeout ?? DefaultStatementTimeout,
            context,
            cancellationToken);
    }

    /// <summary>What a refresh of transformations that are named covers, going by what it takes along.</summary>
    internal static DataRefreshScope ScopeOf(bool withUpstream, bool withDownstream) => (withUpstream, withDownstream) switch
    {
        (true, true) => DataRefreshScope.SelectedWithUpstreamAndDownstream,
        (true, false) => DataRefreshScope.SelectedWithUpstream,
        (false, true) => DataRefreshScope.SelectedWithDownstream,
        _ => DataRefreshScope.Selected,
    };

    /// <summary>Starts a refresh of every registered transformation, as <see cref="RefreshAllAsync"/> does, and returns once the run is recorded.</summary>
    public Task<StartedDataRefresh> StartAllAsync(
        DataRefreshType type = DataRefreshType.Incremental,
        TimeSpan? statementTimeout = null,
        SqlContext? context = null,
        CancellationToken cancellationToken = default) =>
        StartAsync(DataRefreshScope.All, [], type, statementTimeout ?? DefaultStatementTimeout, context, cancellationToken);

    /// <summary>
    /// Asks for a run to be cancelled, whichever process runs it. The request is recorded,
    /// and the run stops when it next looks, within <see cref="CancelCheckInterval"/>: the
    /// load it is at is undone, and it and the executions whose turn had not come are
    /// recorded as cancelled.
    /// </summary>
    /// <returns>The run as it stands, which is still running, or null when there is no run of that ID.</returns>
    /// <exception cref="InvalidOperationException">The run has ended.</exception>
    public async Task<DataRefreshRun?> RequestCancelAsync(
        Guid runId, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        if (await GetRunAsync(runId, context, cancellationToken) is not { } run)
        {
            return null;
        }

        if (run.Status is not DataRefreshStatus.Running)
        {
            throw new InvalidOperationException(
                $"Run {runId} cannot be cancelled because it has ended: it is recorded as {run.Status.ToString().ToLowerInvariant()}.");
        }

        await sql.ExecuteAsync(
            DataRefreshRegistry.RequestCancel(runId, DateTimeOffset.UtcNow, context?.User), context, cancellationToken);
        return await GetRunAsync(runId, context, cancellationToken);
    }

    /// <summary>
    /// Refreshes every registered transformation, each after the ones it reads, and returns
    /// the run as it was recorded. With nothing registered the run has no executions and
    /// succeeds.
    /// </summary>
    /// <param name="type">How the tables are brought up to date, as for <see cref="RefreshAsync"/>.</param>
    /// <param name="statementTimeout">How long the database is given for one statement, or null for <see cref="DefaultStatementTimeout"/>.</param>
    /// <param name="context">Who asked for the refresh and why, which the run records, or null when that is not known.</param>
    /// <param name="cancellationToken">Stops the run, as for <see cref="RefreshAsync"/>.</param>
    /// <exception cref="InvalidOperationException">
    /// Another run is going on, a transformation is being registered or removed at that
    /// moment, or transformations read each other in a circle. Nothing is recorded then.
    /// </exception>
    /// <exception cref="DatabaseNotSetUpException">The tables that record transformations and their runs do not exist.</exception>
    public Task<DataRefreshRun> RefreshAllAsync(
        DataRefreshType type = DataRefreshType.Incremental,
        TimeSpan? statementTimeout = null,
        SqlContext? context = null,
        CancellationToken cancellationToken = default) =>
        CompleteAsync(StartAllAsync(type, statementTimeout, context, cancellationToken), cancellationToken);

    private static async Task<DataRefreshRun> CompleteAsync(Task<StartedDataRefresh> starting, CancellationToken cancellationToken)
    {
        await using var started = await starting;
        return await started.CompleteAsync(cancellationToken);
    }

    /// <summary>
    /// Records as interrupted every run that is recorded as running although nothing runs it,
    /// which is what a host that stops in the middle of a run leaves. Its executions that had
    /// not ended are recorded as interrupted with it.
    /// </summary>
    /// <returns>
    /// How many runs were recorded as interrupted. None while a run is going on: that one is
    /// not interrupted, and the next run that starts looks again.
    /// </returns>
    /// <exception cref="DatabaseNotSetUpException">The tables that record runs do not exist.</exception>
    /// <remarks>A run does this itself as it starts. A host does it as it starts, so that what it left is not shown as running until then.</remarks>
    public async Task<int> EndInterruptedRunsAsync(SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        await DataRefreshRegistry.RequireAsync(sql, context, cancellationToken);
        await using var held = await sql.TryLockAsync(DataRefreshRegistry.Lock, cancellationToken);
        return held is null ? 0 : await EndInterruptedRunsAsLockHolderAsync(context, cancellationToken);
    }

    /// <summary>For the holder of the lock of refresh runs, who knows that no run is running.</summary>
    private async Task<int> EndInterruptedRunsAsLockHolderAsync(SqlContext? context, CancellationToken cancellationToken)
    {
        var cutShort = await ReadAllAsync(
            DataRefreshRegistry.Runs, DataRefreshRegistry.StillRunning, [], context, cancellationToken);
        if (cutShort.Count > 0)
        {
            await sql.ExecuteAsync(
                new BatchCommand([.. DataRefreshRegistry.Interrupt(DateTimeOffset.UtcNow)]), context, cancellationToken);
        }

        return cutShort.Count;
    }

    /// <summary>Starts a refresh of the transformations a scope covers: takes the lock, plans the run, and records it.</summary>
    /// <param name="scope">What is refreshed beside what was asked for.</param>
    /// <param name="requested">The transformations that were asked for. None when all are refreshed.</param>
    /// <param name="type">How the tables are brought up to date.</param>
    /// <param name="statementTimeout">How long the database is given for one statement.</param>
    /// <param name="context">Who asked for the refresh and why.</param>
    /// <param name="cancellationToken">Cancels starting. Nothing is recorded then.</param>
    private async Task<StartedDataRefresh> StartAsync(
        DataRefreshScope scope,
        IReadOnlyList<string> requested,
        DataRefreshType type,
        TimeSpan statementTimeout,
        SqlContext? context,
        CancellationToken cancellationToken) =>
        await TryStartAsync(scope, requested, type, statementTimeout, context, null, cancellationToken)
        ?? throw await RefusalAsync(context, cancellationToken);

    /// <summary>
    /// Starts a refresh as <see cref="StartAsync(DataRefreshScope, IReadOnlyList{string}, DataRefreshType, TimeSpan, SqlContext?, CancellationToken)"/>
    /// does, unless the lock of refresh runs is held, as it is while another run is going on:
    /// then it starts nothing and returns null.
    /// </summary>
    /// <param name="scope">What is refreshed beside what was asked for.</param>
    /// <param name="requested">The transformations that were asked for. None when all are refreshed.</param>
    /// <param name="type">How the tables are brought up to date.</param>
    /// <param name="statementTimeout">How long the database is given for one statement.</param>
    /// <param name="context">Who asked for the refresh and why.</param>
    /// <param name="alongside">
    /// A command that is run with the ones that record the run, all of them or none, or null
    /// for none. When it fails no run is recorded, and the failure is passed on. It is how
    /// what a schedule records of a moment and the run it starts for it come to be together.
    /// </param>
    /// <param name="cancellationToken">Cancels starting. Nothing is recorded then.</param>
    internal async Task<StartedDataRefresh?> TryStartAsync(
        DataRefreshScope scope,
        IReadOnlyList<string> requested,
        DataRefreshType type,
        TimeSpan statementTimeout,
        SqlContext? context,
        Func<DataRefreshRun, ISqlCommand>? alongside,
        CancellationToken cancellationToken)
    {
        await DataTransformationRegistry.RequireAsync(sql, context, cancellationToken);
        await DataRefreshRegistry.RequireAsync(sql, context, cancellationToken);
        await DataValidationRegistry.RequireAsync(sql, context, cancellationToken);

        // A table is loaded as the engineer's role, so nothing is refreshed in a database that lacks the role.
        await AbcDwRoles.RequireAsync(sql, context, cancellationToken);
        if (!Enum.IsDefined(type))
        {
            throw new ArgumentException("A refresh is a reload or incremental, and this one was asked to be neither.");
        }

        // Held until the run has been recorded as ended, or until this host stops.
        var held = await sql.TryLockAsync(DataRefreshRegistry.Lock, cancellationToken);
        if (held is null)
        {
            return null;
        }

        try
        {
            await EndInterruptedRunsAsLockHolderAsync(context, cancellationToken);

            // Nothing is registered or removed while the lock is held, so what is read here holds for the whole run.
            var graph = await Transformations.GetGraphAsync(context, cancellationToken);
            if (requested.FirstOrDefault(id => !graph.Contains(id)) is { } unregistered)
            {
                throw new InvalidOperationException($"Transformation '{unregistered}' is not registered.");
            }

            var covered = scope is DataRefreshScope.All
                ? graph.TransformationIds.ToHashSet(StringComparer.Ordinal)
                : requested.ToHashSet(StringComparer.Ordinal);
            if (scope is DataRefreshScope.SelectedWithUpstream or DataRefreshScope.SelectedWithUpstreamAndDownstream)
            {
                covered.UnionWith(requested
                    .SelectMany(id => graph.GetUpstream(id, transitive: true))
                    .Where(read => read.Kind is DataTransformationDependencyKind.Transformation && graph.Contains(read.Id))
                    .Select(read => read.Id));
            }

            // What reads what was asked for, and not what that reads beside it.
            if (scope is DataRefreshScope.SelectedWithDownstream or DataRefreshScope.SelectedWithUpstreamAndDownstream)
            {
                covered.UnionWith(requested.SelectMany(id => graph.GetDownstream(id, transitive: true)));
            }

            // Several transformations that were named, and that are all there are, make a run
            // of everything, and it is recorded as one. One that was named alone is a run of
            // that one, also when no other is registered.
            if (covered.Count > 1 && covered.Count == graph.TransformationIds.Count)
            {
                scope = DataRefreshScope.All;
            }

            // What the run covers is put in order by itself, so a circle among others does not stand in its way.
            var order = graph.GetOrder(covered);
            var revisions = (await Transformations.ListAsync(context, cancellationToken))
                .ToDictionary(transformation => transformation.Id, transformation => transformation.Revision, StringComparer.Ordinal);

            var startedAt = DateTimeOffset.UtcNow;
            var runId = Guid.CreateVersion7(startedAt);
            var executions = order
                .Select((id, position) => new DataRefreshExecution(
                    Guid.CreateVersion7(startedAt),
                    runId,
                    startedAt,
                    id,
                    position,
                    Requested: scope is DataRefreshScope.All || requested.Contains(id),
                    revisions[id],
                    DataRefreshStatus.Pending,
                    StartedAt: null,
                    CompletedAt: null,
                    Reason: null,
                    RowsRead: null,
                    RowsAdded: null,
                    RowsChanged: null,
                    RowsDeleted: null,
                    RowsBefore: null,
                    RowsAfter: null,
                    Validations: null,
                    ValidationWarnings: null,
                    ValidationErrors: null))
                .ToArray();
            var run = new DataRefreshRun(
                runId,
                scope,
                context?.User,
                context?.Comment,
                DataRefreshStatus.Running,
                startedAt,
                CompletedAt: null,
                CancelRequestedAt: null,
                executions)
            {
                Type = type,
            };
            ISqlCommand[] with = alongside is null ? [] : [alongside(run)];
            await sql.ExecuteAsync(new BatchCommand([.. DataRefreshRegistry.Start(run), .. with]), context, cancellationToken);
            return new StartedDataRefresh(
                (await GetRunAsync(runId, context, CancellationToken.None))!,
                held,
                stop => CompleteAsync(runId, executions, graph, type, statementTimeout, context, stop));
        }
        catch
        {
            await held.DisposeAsync();
            throw;
        }
    }

    /// <summary>
    /// Brings a run that was recorded as started to its end: its executions one after
    /// another, and then the run itself. It stops when it is told to, and when a request to
    /// cancel it has been recorded, by whichever process.
    /// </summary>
    private async Task<DataRefreshRun> CompleteAsync(
        Guid runId,
        IReadOnlyList<DataRefreshExecution> executions,
        DataTransformationGraph graph,
        DataRefreshType type,
        TimeSpan statementTimeout,
        SqlContext? context,
        CancellationToken cancellationToken)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using var ended = new CancellationTokenSource();
        var watch = WatchForCancelRequestAsync(runId, stop, context, ended.Token);
        var outcomes = new Dictionary<string, DataRefreshStatus>(StringComparer.Ordinal);
        try
        {
            // The run is recorded as started, so it is recorded as ended whatever happens
            // next, also when it was cancelled.
            foreach (var execution in executions)
            {
                outcomes[execution.TransformationId] = await ExecuteAsync(
                    execution, graph, outcomes, type, statementTimeout, context, stop.Token);
            }
        }
        finally
        {
            ended.Cancel();
            await watch;
        }

        var status =
            outcomes.Values.Contains(DataRefreshStatus.Failed) ? DataRefreshStatus.Failed
            : outcomes.Values.Contains(DataRefreshStatus.Cancelled) ? DataRefreshStatus.Cancelled
            : DataRefreshStatus.Succeeded;
        await sql.ExecuteAsync(
            DataRefreshRegistry.FinishRun(runId, status, DateTimeOffset.UtcNow), context, CancellationToken.None);
        return (await GetRunAsync(runId, context, CancellationToken.None))!;
    }

    /// <summary>
    /// Looks every <see cref="CancelCheckInterval"/> whether a request to cancel a run has
    /// been recorded, and stops the run when one has. It ends when the run has.
    /// </summary>
    private async Task WatchForCancelRequestAsync(
        Guid runId, CancellationTokenSource stop, SqlContext? context, CancellationToken ended)
    {
        while (!ended.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(CancelCheckInterval, ended);
                var requests = await ReadAllAsync(
                    DataRefreshRegistry.CancelRequests, DataRefreshRegistry.OfRun(runId), [], context, ended);
                if (requests.Count > 0)
                {
                    stop.Cancel();
                    return;
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception)
            {
                // A look that fails is one look missed. The next one is as good.
            }
        }
    }

    /// <summary>
    /// What a refresh that cannot have the lock of refresh runs is refused with: the run that
    /// is going on, or, when none is recorded, what else holds the lock for a moment.
    /// </summary>
    private async Task<InvalidOperationException> RefusalAsync(SqlContext? context, CancellationToken cancellationToken)
    {
        var running = await sql.QueryAsync(
            new GetRowsQuery(DataRefreshRegistry.Runs, 1)
            {
                Filters = DataRefreshRegistry.StillRunning,
                Sorts = DataRefreshRegistry.NewestRunFirst,
            },
            context,
            cancellationToken);
        if (running.Rows.Count == 0)
        {
            return new InvalidOperationException(
                "A refresh cannot start at this moment, because a transformation is being registered or removed, or " +
                "another refresh is starting. Try again.");
        }

        var run = DataRefreshRegistry.ToRun(new RegistryRow(running.Columns, running.Rows[0]), [], null);
        return new InvalidOperationException(
            $"A refresh is already running: run {run.Id}, started at {run.StartedAt.UtcDateTime:yyyy-MM-dd HH:mm:ss} UTC" +
            (run.RequestedBy is { } user ? $" by {user}" : "") +
            ". Only one can run at a time.");
    }

    /// <summary>
    /// Brings one execution of a run to its end: passes it over when the run was cancelled or
    /// a transformation it reads did not succeed in the run, and publishes it otherwise.
    /// </summary>
    /// <param name="execution">The execution, which is recorded as waiting.</param>
    /// <param name="graph">What each transformation reads.</param>
    /// <param name="outcomes">How the executions of the run that came before this one ended, by transformation.</param>
    /// <param name="type">How the run was asked to bring its tables up to date.</param>
    /// <param name="statementTimeout">How long the database is given for one statement.</param>
    /// <param name="context">Who asked for the refresh and why.</param>
    /// <param name="cancellationToken">Stops the run.</param>
    /// <returns>How the execution ended, as it is recorded.</returns>
    private async Task<DataRefreshStatus> ExecuteAsync(
        DataRefreshExecution execution,
        DataTransformationGraph graph,
        IReadOnlyDictionary<string, DataRefreshStatus> outcomes,
        DataRefreshType type,
        TimeSpan statementTimeout,
        SqlContext? context,
        CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return await PassOverAsync(
                execution, DataRefreshStatus.Cancelled, "The run was cancelled before its turn came.", context);
        }

        var unmet = graph.GetUpstream(execution.TransformationId)
            .Where(read => read.Kind is DataTransformationDependencyKind.Transformation
                && outcomes.TryGetValue(read.Id, out var outcome)
                && outcome is not DataRefreshStatus.Succeeded)
            .Select(read => read.Id)
            .ToArray();
        if (unmet.Length > 0)
        {
            var reason = unmet.Length == 1
                ? $"{unmet[0]}, which it reads, {(outcomes[unmet[0]] is DataRefreshStatus.Failed ? "failed" : "was skipped")} in this run."
                : $"{string.Join(", ", unmet)}, which it reads, did not succeed in this run.";
            return await PassOverAsync(execution, DataRefreshStatus.Skipped, reason, context);
        }

        await sql.ExecuteAsync(
            DataRefreshRegistry.StartExecution(execution.Id, DateTimeOffset.UtcNow), context, CancellationToken.None);
        var (status, why, rowsBefore, load) = await PublishAsync(execution, type, statementTimeout, context, cancellationToken);
        if (status is not DataRefreshStatus.Succeeded)
        {
            // Which load it was at was recorded with the rows, and went with them when they were undone.
            await sql.ExecuteAsync(
                new BatchCommand(
                [
                    DataRefreshRegistry.Finish(execution.Id, status, DateTimeOffset.UtcNow, why, rowsBefore),
                    .. load is { } chosen
                        ? [DataRefreshRegistry.RecordLoad(execution, chosen.Type, chosen.ReloadReason)]
                        : Array.Empty<ISqlCommand>(),
                ]),
                context,
                CancellationToken.None);
        }

        // How it ended is read back: when the connection is lost as the rows are published,
        // they can be published without this having been told.
        var recorded = await ReadAllAsync(
            DataRefreshRegistry.Executions, DataRefreshRegistry.IdIs(execution.Id), [], context, CancellationToken.None);
        var ended = DataRefreshRegistry.ToExecution(recorded[0]).Status;
        if (ended is DataRefreshStatus.Succeeded)
        {
            await CheckValidationsAsync(execution, context, cancellationToken);
        }

        return ended;
    }

    /// <summary>
    /// Checks the validations of a transformation against the rows an execution has just
    /// published, and records with the execution how many there were and how many did not pass.
    /// </summary>
    /// <remarks>
    /// Nothing that goes wrong here is passed on, and nothing is recorded with the execution
    /// when the validations were not all checked, as when the run is cancelled meanwhile. The
    /// rows are published either way, and a validation that was not checked says so itself.
    /// </remarks>
    private async Task CheckValidationsAsync(
        DataRefreshExecution execution, SqlContext? context, CancellationToken cancellationToken)
    {
        try
        {
            var summary = await Validations.CheckAfterPublicationAsync(
                DataValidationSubject.Transformation(execution.TransformationId), execution.Id, context, cancellationToken);
            await sql.ExecuteAsync(
                DataRefreshRegistry.RecordValidations(execution.Id, summary), context, CancellationToken.None);
        }
        catch (Exception)
        {
            // So that the run is always brought to an end.
        }
    }

    private async Task<DataRefreshStatus> PassOverAsync(
        DataRefreshExecution execution, DataRefreshStatus status, string reason, SqlContext? context)
    {
        await sql.ExecuteAsync(
            DataRefreshRegistry.PassOver(execution.Id, status, DateTimeOffset.UtcNow, reason), context, CancellationToken.None);
        return status;
    }

    /// <summary>
    /// Publishes one transformation in a transaction of its own, and says how that ended. An
    /// execution that succeeded has been recorded as such in that transaction, with what its
    /// table held before and holds now; one that did not has yet to be.
    /// </summary>
    /// <returns>
    /// How it ended, why when it did not succeed, how many rows the table held before
    /// anything was done to it, which is null when it ended before they were counted, and
    /// which load it ran, which is null when it ended before one was chosen.
    /// </returns>
    private async Task<(DataRefreshStatus Status, string? Reason, long? RowsBefore, (DataRefreshType Type, DataRefreshReloadReason? ReloadReason)? Load)>
        PublishAsync(
            DataRefreshExecution execution,
            DataRefreshType type,
            TimeSpan statementTimeout,
            SqlContext? context,
            CancellationToken cancellationToken)
    {
        var transformationId = execution.TransformationId;
        var executionId = execution.Id;
        long? rowsBefore = null;
        (DataRefreshType Type, DataRefreshReloadReason? ReloadReason)? load = null;
        try
        {
            var transformation = await Transformations.GetAsync(transformationId, context, cancellationToken);
            if (transformation is null)
            {
                return (DataRefreshStatus.Failed, "It is no longer registered.", rowsBefore, load);
            }

            var problems = await Transformations.GetProblemsAsync(transformation.Id, context, cancellationToken);
            if (problems.Count > 0)
            {
                return (
                    DataRefreshStatus.Failed,
                    $"It no longer agrees with what is registered, so it was not refreshed. {string.Join(" ", problems)}",
                    rowsBefore,
                    load);
            }

            var objects = new DataTransformationInternalDefinition(
                transformation, sql.Dialect, await Transformations.ValuesOfAsync(transformation, context, cancellationToken));
            var table = objects.OutputTable.Name;

            // Which definition published what the table holds, for a run that is to refresh incrementally.
            var published = type is DataRefreshType.Incremental && transformation.IsIncremental
                ? (await ReadAllAsync(
                    DataRefreshRegistry.Publications,
                    DataRefreshRegistry.OfTransformation(transformationId),
                    [],
                    context,
                    cancellationToken))
                    .Select(DataRefreshRegistry.ToPublication)
                    .FirstOrDefault()
                : null;

            // A database that was set up before it kept which tables hold rows of an earlier value keeps none.
            var keepsEarlierValues = await DataRefreshRegistry.KeepsEarlierValuesAsync(sql, context, cancellationToken);

            // Disposing the batch without committing it undoes everything it did.
            await using var batch = await sql.BeginBatchAsync(context, statementTimeout, cancellationToken);

            // The rows are counted in the transaction that loads them, so the count before is
            // what the load started from, whatever else writes to the table.
            var countRows = new GetRowsQuery(table, 1) { Columns = [transformation.MergeKeyColumns[0]] };
            rowsBefore = (await batch.QueryAsync(countRows, cancellationToken)).TotalRowCount;

            // A reload leaves the table holding what the full query returns now: it adds,
            // changes, and deletes rows, also when the table holds what another revision
            // produced. An incremental load adds and changes the rows the incremental query
            // returns, which is only right for a table that holds what this definition published.
            load = type is DataRefreshType.Reload ? (DataRefreshType.Reload, null)
                : !transformation.IsIncremental ? (DataRefreshType.Reload, DataRefreshReloadReason.NoIncrementalSql)
                : rowsBefore == 0 ? (DataRefreshType.Reload, DataRefreshReloadReason.EmptyTable)
                : published?.Revision != transformation.Revision ? (DataRefreshType.Reload, DataRefreshReloadReason.DefinitionChanged)
                : (DataRefreshType.Incremental, null);
            await batch.ExecuteAsync(
                new ExecuteProcedureCommand(
                    load.Value.Type is DataRefreshType.Incremental ? objects.UpsertProcedure!.Name : objects.LoadProcedure.Name),
                cancellationToken);
            var counts = await batch.QueryAsync(new GetLoadCountsQuery(), cancellationToken);
            await batch.ExecuteAsync(
                DataRefreshRegistry.RecordLoad(execution, load.Value.Type, load.Value.ReloadReason), cancellationToken);

            var rowsAfter = (await batch.QueryAsync(countRows, cancellationToken)).TotalRowCount;
            var publishedAt = DateTimeOffset.UtcNow;
            await batch.ExecuteAsync(
                DataRefreshRegistry.Publish(new DataTransformationPublication(
                    transformation.Id, transformation.Revision, executionId, publishedAt, rowsAfter)),
                cancellationToken);

            // A reload leaves every row as the present values of the variables produce it. An
            // incremental load leaves the rows it does not touch as they were loaded.
            if (keepsEarlierValues && load.Value.Type is DataRefreshType.Reload)
            {
                await batch.ExecuteAsync(DataRefreshRegistry.DeleteEarlierValues(transformation.Id), cancellationToken);
            }

            // What checking its validations found was found of the rows it held before. It
            // goes with them, so that no validation is taken to have passed for rows it has
            // not been checked against.
            await batch.ExecuteAsync(
                DataValidationRegistry.DeleteResults(DataValidationSubject.Transformation(transformation.Id)),
                cancellationToken);
            await batch.ExecuteAsync(
                DataRefreshRegistry.Succeed(executionId, publishedAt, counts, rowsBefore.Value, rowsAfter),
                cancellationToken);
            await batch.CommitAsync(cancellationToken);
            return (DataRefreshStatus.Succeeded, null, rowsBefore, load);
        }
        catch (Exception) when (cancellationToken.IsCancellationRequested)
        {
            // Engines report a statement that was stopped in ways of their own.
            return (DataRefreshStatus.Cancelled, "It was cancelled before its rows were published.", rowsBefore, load);
        }
        catch (SqlLoadException refused)
        {
            return (DataRefreshStatus.Failed, $"Its input was refused. {refused.Message}", rowsBefore, load);
        }
        catch (Exception failure)
        {
            // Whatever stopped it is why it failed. Nothing is passed on, so that the run is
            // always brought to an end.
            return (
                DataRefreshStatus.Failed,
                await DescribeFailureAsync(transformationId, failure.Message, context),
                rowsBefore,
                load);
        }
    }

    /// <summary>
    /// Why a load failed, in words. When the database refused the rows because of a constraint
    /// the table was given, it names the constraint, which nobody chose and nobody has seen: what
    /// is said then is what the constraint asks. Anything else is said as the database said it.
    /// </summary>
    private async Task<string> DescribeFailureAsync(string transformationId, string message, SqlContext? context)
    {
        try
        {
            var transformation = await Transformations.GetAsync(transformationId, context, CancellationToken.None);
            var broken = (await Transformations.GetConstraintsAsync(transformationId, context, CancellationToken.None))
                .FirstOrDefault(constraint => message.Contains(constraint.Name, StringComparison.OrdinalIgnoreCase));
            if (transformation is null)
            {
                return message;
            }

            // A foreign key of another transformation, whose rows still refer to rows this refresh would leave out.
            if (broken is null)
            {
                var (referrer, foreignKey) = (await Transformations.GetReferringAsync(transformationId, context, CancellationToken.None))
                    .FirstOrDefault(each => message.Contains(each.ForeignKey.Name, StringComparison.OrdinalIgnoreCase));
                return foreignKey is null
                    ? message
                    : $"Its input was refused. It leaves out rows that rows of transformation '{referrer}' still refer to, " +
                      $"and that table has the constraint that {foreignKey.Describe([])}.";
            }

            var words = broken.Describe(transformation.TableColumns);
            return broken.Kind switch
            {
                DataTransformationConstraintKind.Unique =>
                    $"Its input was refused. It returns rows that hold the same " +
                    $"{string.Join(", ", broken.Columns.Select(column => column.Name))}, and its table has the constraint that {words}.",
                DataTransformationConstraintKind.ForeignKey =>
                    $"Its input was refused. It returns a row that refers to a row of {broken.Target!.Describe()} that is not " +
                    $"there, and its table has the constraint that {words}.",
                _ => $"Its input was refused. It returns a row that does not meet the check that {words}.",
            };
        }
        catch (Exception)
        {
            // What the database said is still why it failed.
            return message;
        }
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
            new GetRowsQuery(DataRefreshRegistry.Runs, limit, offset) { Sorts = DataRefreshRegistry.NewestRunFirst },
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
                Sorts = DataRefreshRegistry.NewestExecutionFirst,
            },
            context,
            cancellationToken);
        var rows = page.Rows.Select(values => new RegistryRow(page.Columns, values)).ToArray();

        // Which load each of them ran is recorded apart, and read for the runs of this page in one go.
        var executions = DataRefreshRegistry.ToExecutions(rows, []);
        var loads = executions.Count == 0
            ? []
            : await ReadAllAsync(
                DataRefreshRegistry.ExecutionLoads,
                DataRefreshRegistry.LoadsOfTransformationBetween(
                    transformationId,
                    executions.Min(execution => execution.RunStartedAt),
                    executions.Max(execution => execution.RunStartedAt)),
                [],
                context,
                cancellationToken);
        return new DataRefreshPage<DataRefreshExecution>(DataRefreshRegistry.ToExecutions(rows, loads), page.TotalRowCount);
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
        var execution = latest.Items.Count == 0 ? null : latest.Items[0];
        return new DataTransformationState(
            publications.Count == 0 ? null : DataRefreshRegistry.ToPublication(publications[0]),
            execution)
        {
            Cleared = await ReadClearedAsync(transformationId, execution, context, cancellationToken),
        };
    }

    /// <summary>
    /// The earlier values of environment variables that the table of a transformation still
    /// holds rows of, in order of the variables' names: for each variable its SQL names that
    /// was given another value since the table was last loaded whole, the value it had then.
    /// Empty when the table holds what the present values produce, and in a database that was
    /// set up before this was kept.
    /// </summary>
    public async Task<IReadOnlyList<DataTransformationEarlierValue>> GetEarlierValuesAsync(
        string transformationId, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        DataTransformation.CheckId(transformationId);
        if (!await DataRefreshRegistry.KeepsEarlierValuesAsync(sql, context, cancellationToken))
        {
            return [];
        }

        return (await ReadAllAsync(
                DataRefreshRegistry.EarlierValues,
                DataRefreshRegistry.OfTransformation(transformationId),
                [],
                context,
                cancellationToken))
            .Select(DataRefreshRegistry.ToEarlierValue)
            .OrderBy(earlier => earlier.Variable, StringComparer.Ordinal)
            .ToArray();
    }

    /// <summary>
    /// The latest change that cleared the table of a transformation, when no refresh of it has
    /// run since. A refresh cannot run while a transformation is changed, so one that started
    /// after the change is one that ran since.
    /// </summary>
    private async Task<DataTransformationTableCleared?> ReadClearedAsync(
        string transformationId, DataRefreshExecution? latest, SqlContext? context, CancellationToken cancellationToken)
    {
        var clearings = await ReadAllAsync(
            DataTransformationRegistry.Clearings, DataTransformationRegistry.ClearingOf(transformationId), [], context, cancellationToken);
        DataTransformationTableCleared? cleared = null;
        foreach (var (by, sequence) in clearings.Select(DataTransformationRegistry.ClearedBy))
        {
            var entries = await ReadAllAsync(
                DataTransformationRegistry.Changes, DataTransformationRegistry.ChangeIs(by, sequence), [], context, cancellationToken);
            if (entries.Count == 1 && DataTransformationRegistry.ToChange(entries[0]) is var change
                && (cleared is null || change.ChangedAt > cleared.At))
            {
                cleared = new DataTransformationTableCleared(by, sequence, change.ChangedAt, change.ChangedBy);
            }
        }

        return cleared is not null && (latest is null || latest.RunStartedAt < cleared.At) ? cleared : null;
    }

    // Helpers

    /// <summary>The run a row of the run table records, with its executions, which are read for it.</summary>
    private async Task<DataRefreshRun> ToRunAsync(RegistryRow run, SqlContext? context, CancellationToken cancellationToken)
    {
        var id = DataRefreshRegistry.RunIdOf(run);
        var executions = await ReadAllAsync(
            DataRefreshRegistry.Executions, DataRefreshRegistry.OfRun(id), DataRefreshRegistry.RunOrder, context, cancellationToken);
        var requests = await ReadAllAsync(
            DataRefreshRegistry.CancelRequests, DataRefreshRegistry.OfRun(id), [], context, cancellationToken);
        var types = await ReadAllAsync(DataRefreshRegistry.RunTypes, DataRefreshRegistry.OfRun(id), [], context, cancellationToken);
        var loads = await ReadAllAsync(
            DataRefreshRegistry.ExecutionLoads, DataRefreshRegistry.OfRun(id), [], context, cancellationToken);
        return DataRefreshRegistry.ToRun(
            run,
            executions,
            requests.Count == 0 ? null : DataRefreshRegistry.CancelRequestedAt(requests[0]),
            types.Count == 0 ? null : types[0],
            loads);
    }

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
