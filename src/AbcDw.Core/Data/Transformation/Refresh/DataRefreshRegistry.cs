namespace AbcDw;

/// <summary>
/// The tables that record what refreshing transformations did, in the schema of the
/// transformation registry: each run, the execution of each transformation in a run, and what
/// the table of each transformation holds now. And how a row of each is written and read.
/// </summary>
/// <remarks>
/// <para>
/// What a transformation is meant to be is recorded by <see cref="DataTransformationRegistry"/>.
/// These tables record what happened to it, which changes with every refresh and is kept
/// apart from its definition.
/// </para>
/// <para>
/// A run and its executions stay after a transformation is removed. What the transformation's
/// table held goes with the table.
/// </para>
/// <para>
/// The tables are AbcDw's own. They are created when the database is set up, as
/// <see cref="AbcDwDatabase"/> describes, and never on the way to refreshing something.
/// </para>
/// </remarks>
internal static class DataRefreshRegistry
{
    public static readonly SqlObjectName Runs = new(DataTransformationRegistry.Schema, "refresh_run");
    public static readonly SqlObjectName Executions = new(DataTransformationRegistry.Schema, "refresh_execution");
    public static readonly SqlObjectName Publications = new(DataTransformationRegistry.Schema, "transformation_publication");

    public static readonly SqlObjectName CancelRequests = new(DataTransformationRegistry.Schema, "refresh_cancel_request");
    public static readonly SqlObjectName RunTypes = new(DataTransformationRegistry.Schema, "refresh_run_type");
    public static readonly SqlObjectName ExecutionLoads = new(DataTransformationRegistry.Schema, "refresh_execution_load");
    public static readonly SqlObjectName EarlierValues = new(DataTransformationRegistry.Schema, "transformation_earlier_value");

    /// <summary>
    /// The name of the lock that a refresh run holds for itself while it runs, and that
    /// registering or removing a transformation shares. So one run runs at a time, on
    /// whichever host, and nothing that is registered changes under it.
    /// </summary>
    public const string Lock = "abcdw_refresh";

    private static readonly SqlColumnName Id = new("id");
    private static readonly SqlColumnName Scope = new("scope");
    private static readonly SqlColumnName RequestedBy = new("requested_by");
    private static readonly SqlColumnName Comment = new("comment");
    private static readonly SqlColumnName Status = new("status");
    private static readonly SqlColumnName StartedAt = new("started_at");
    private static readonly SqlColumnName CompletedAt = new("completed_at");
    private static readonly SqlColumnName RunId = new("run_id");
    private static readonly SqlColumnName RunStartedAt = new("run_started_at");
    private static readonly SqlColumnName TransformationId = new("transformation_id");
    private static readonly SqlColumnName Position = new("position");
    private static readonly SqlColumnName Requested = new("requested");
    private static readonly SqlColumnName Revision = new("revision");
    private static readonly SqlColumnName Reason = new("reason");
    private static readonly SqlColumnName RowsRead = new("rows_read");
    private static readonly SqlColumnName RowsAdded = new("rows_added");
    private static readonly SqlColumnName RowsChanged = new("rows_changed");
    private static readonly SqlColumnName RowsBefore = new("rows_before");
    private static readonly SqlColumnName RowsAfter = new("rows_after");
    private static readonly SqlColumnName RowsDeleted = new("rows_deleted");
    private static readonly SqlColumnName Validations = new("validations");
    private static readonly SqlColumnName ValidationWarnings = new("validation_warnings");
    private static readonly SqlColumnName ValidationErrors = new("validation_errors");
    private static readonly SqlColumnName ExecutionId = new("execution_id");
    private static readonly SqlColumnName PublishedAt = new("published_at");
    private static readonly SqlColumnName RowCount = new("row_count");
    private static readonly SqlColumnName RequestedAt = new("requested_at");
    private static readonly SqlColumnName Type = new("type");
    private static readonly SqlColumnName Load = new("load");
    private static readonly SqlColumnName ReloadReason = new("reload_reason");
    private static readonly SqlColumnName Variable = new("variable");
    private static readonly SqlColumnName Kind = new("kind");
    private static readonly SqlColumnName Value = new("value");
    private static readonly SqlColumnName ChangedAt = new("changed_at");

    /// <summary>The tables, each after the ones its foreign keys refer to. They come after the tables of the transformations.</summary>
    public static IReadOnlyList<SqlTable> Tables { get; } =
    [
        new SqlTable
        {
            Name = Runs,
            Columns =
            [
                new SqlColumn { Name = Id, DataKind = SqlDataKind.Uuid, IsNullable = false },
                Text(Scope, 40),
                Text(RequestedBy, SqlContext.MaxUserLength, isNullable: true),
                Text(Comment, SqlContext.MaxCommentLength, isNullable: true),
                Text(Status, 40),
                new SqlColumn { Name = StartedAt, DataKind = SqlDataKind.DateTimeOffset, IsNullable = false },
                new SqlColumn { Name = CompletedAt, DataKind = SqlDataKind.DateTimeOffset },
            ],
            KeyColumns = [Id],

            // The runs are listed newest first.
            Indexes = [new SqlIndex { Name = "ix_refresh_run_started_at", KeyColumns = [new SqlSort(StartedAt)] }],
        },

        // The transformation is recorded by its ID alone, so that what it did stays when it is removed.
        new SqlTable
        {
            Name = Executions,
            Columns =
            [
                new SqlColumn { Name = Id, DataKind = SqlDataKind.Uuid, IsNullable = false },
                new SqlColumn { Name = RunId, DataKind = SqlDataKind.Uuid, IsNullable = false },

                // When its run started, which every execution has, also one that never starts.
                new SqlColumn { Name = RunStartedAt, DataKind = SqlDataKind.DateTimeOffset, IsNullable = false },
                Text(TransformationId, DataTransformation.MaxIdLength),
                new SqlColumn { Name = Position, DataKind = SqlDataKind.Int32, IsNullable = false },
                new SqlColumn { Name = Requested, DataKind = SqlDataKind.Boolean, IsNullable = false },
                new SqlColumn { Name = Revision, DataKind = SqlDataKind.Int32, IsNullable = false },
                Text(Status, 40),
                new SqlColumn { Name = StartedAt, DataKind = SqlDataKind.DateTimeOffset },
                new SqlColumn { Name = CompletedAt, DataKind = SqlDataKind.DateTimeOffset },
                new SqlColumn { Name = Reason, DataKind = SqlDataKind.String },
                new SqlColumn { Name = RowsRead, DataKind = SqlDataKind.Int64 },
                new SqlColumn { Name = RowsAdded, DataKind = SqlDataKind.Int64 },
                new SqlColumn { Name = RowsChanged, DataKind = SqlDataKind.Int64 },
                new SqlColumn { Name = RowsDeleted, DataKind = SqlDataKind.Int64 },

                // What the table held before and after.
                new SqlColumn { Name = RowsBefore, DataKind = SqlDataKind.Int64 },
                new SqlColumn { Name = RowsAfter, DataKind = SqlDataKind.Int64 },

                // How the transformation's validations went when they were checked against
                // what it published: how many there were, and how many of each severity did
                // not pass.
                new SqlColumn { Name = Validations, DataKind = SqlDataKind.Int32 },
                new SqlColumn { Name = ValidationWarnings, DataKind = SqlDataKind.Int32 },
                new SqlColumn { Name = ValidationErrors, DataKind = SqlDataKind.Int32 },
            ],
            KeyColumns = [Id],
            Indexes =
            [
                // The executions of one run, in the order they ran.
                new SqlIndex
                {
                    Name = "ix_refresh_execution_run",
                    KeyColumns = [new SqlSort(RunId), new SqlSort(Position)],
                },

                // The executions of one transformation, newest first.
                new SqlIndex
                {
                    Name = "ix_refresh_execution_transformation",
                    KeyColumns = [new SqlSort(TransformationId), new SqlSort(RunStartedAt)],
                },
            ],
            ForeignKeys =
            [
                new SqlForeignKey
                {
                    Name = "fk_refresh_execution_refresh_run",
                    Columns = [RunId],
                    ReferencedTable = Runs,
                    ReferencedColumns = [Id],
                },
            ],
        },

        // At most one row for a transformation: what its table holds. There is none until the
        // transformation has been published.
        new SqlTable
        {
            Name = Publications,
            Columns =
            [
                Text(TransformationId, DataTransformation.MaxIdLength),
                new SqlColumn { Name = Revision, DataKind = SqlDataKind.Int32, IsNullable = false },
                new SqlColumn { Name = ExecutionId, DataKind = SqlDataKind.Uuid, IsNullable = false },
                new SqlColumn { Name = PublishedAt, DataKind = SqlDataKind.DateTimeOffset, IsNullable = false },
                new SqlColumn { Name = RowCount, DataKind = SqlDataKind.Int64, IsNullable = false },
            ],
            KeyColumns = [TransformationId],
            ForeignKeys =
            [
                new SqlForeignKey
                {
                    Name = "fk_transformation_publication_transformation",
                    Columns = [TransformationId],
                    ReferencedTable = DataTransformationRegistry.Transformations,
                    ReferencedColumns = [new SqlColumnName("id")],
                },
                new SqlForeignKey
                {
                    Name = "fk_transformation_publication_refresh_execution",
                    Columns = [ExecutionId],
                    ReferencedTable = Executions,
                    ReferencedColumns = [Id],
                },
            ],
        },

        // At most one row for a run: that it was asked to stop, which the process that runs it looks for.
        new SqlTable
        {
            Name = CancelRequests,
            Columns =
            [
                new SqlColumn { Name = RunId, DataKind = SqlDataKind.Uuid, IsNullable = false },
                new SqlColumn { Name = RequestedAt, DataKind = SqlDataKind.DateTimeOffset, IsNullable = false },
                Text(RequestedBy, SqlContext.MaxUserLength, isNullable: true),
            ],
            KeyColumns = [RunId],
            ForeignKeys =
            [
                new SqlForeignKey
                {
                    Name = "fk_refresh_cancel_request_refresh_run",
                    Columns = [RunId],
                    ReferencedTable = Runs,
                    ReferencedColumns = [Id],
                },
            ],
        },

        // At most one row for a run: how it was asked to refresh, by a reload or incrementally.
        // A run without a row was recorded before the two were told apart, and was a reload.
        // A table of its own because it came later than the table of the runs, and setting a
        // database up creates a table that is missing and never changes one that is there.
        new SqlTable
        {
            Name = RunTypes,
            Columns =
            [
                new SqlColumn { Name = RunId, DataKind = SqlDataKind.Uuid, IsNullable = false },
                Text(Type, 40),
            ],
            KeyColumns = [RunId],
            ForeignKeys =
            [
                new SqlForeignKey
                {
                    Name = "fk_refresh_run_type_refresh_run",
                    Columns = [RunId],
                    ReferencedTable = Runs,
                    ReferencedColumns = [Id],
                },
            ],
        },

        // At most one row for an execution: which load it ran, and why it reloaded when its run
        // was asked to refresh incrementally. An execution without a row did not get as far as
        // choosing, or was recorded before the two were told apart. It holds what the
        // executions are found by, a run or a transformation, so that the rows of a list of
        // executions are read in one go.
        new SqlTable
        {
            Name = ExecutionLoads,
            Columns =
            [
                new SqlColumn { Name = ExecutionId, DataKind = SqlDataKind.Uuid, IsNullable = false },
                new SqlColumn { Name = RunId, DataKind = SqlDataKind.Uuid, IsNullable = false },
                new SqlColumn { Name = RunStartedAt, DataKind = SqlDataKind.DateTimeOffset, IsNullable = false },
                Text(TransformationId, DataTransformation.MaxIdLength),
                Text(Load, 40),
                Text(ReloadReason, 40, isNullable: true),
            ],
            KeyColumns = [ExecutionId],
            Indexes =
            [
                new SqlIndex { Name = "ix_refresh_execution_load_run", KeyColumns = [new SqlSort(RunId)] },
                new SqlIndex
                {
                    Name = "ix_refresh_execution_load_transformation",
                    KeyColumns = [new SqlSort(TransformationId), new SqlSort(RunStartedAt)],
                },
            ],
            ForeignKeys =
            [
                new SqlForeignKey
                {
                    Name = "fk_refresh_execution_load_refresh_execution",
                    Columns = [ExecutionId],
                    ReferencedTable = Executions,
                    ReferencedColumns = [Id],
                },
            ],
        },
    ];

    /// <summary>
    /// The table that says which tables hold rows that were loaded with an earlier value of an
    /// environment variable. It came later than the others and is asked for only by what has to
    /// do with variables, so a database that was set up before it goes on refreshing as it did.
    /// </summary>
    public static IReadOnlyList<SqlTable> VariableTables { get; } =
    [
        // A row for a transformation and a variable its SQL names: the value the variable had
        // when the transformation's table was last loaded whole, which is not the value it has
        // now. There is none while the table holds what the present values produce: a reload
        // takes the rows of its transformation away, and so does clearing its table.
        new SqlTable
        {
            Name = EarlierValues,
            Columns =
            [
                Text(TransformationId, DataTransformation.MaxIdLength),
                Text(Variable, EnvironmentVariable.MaxNameLength),
                Text(Kind, 20),
                Text(Value, EnvironmentVariable.MaxValueLength),
                new SqlColumn { Name = ChangedAt, DataKind = SqlDataKind.DateTimeOffset, IsNullable = false },
            ],
            KeyColumns = [TransformationId, Variable],
            ForeignKeys =
            [
                new SqlForeignKey
                {
                    Name = "fk_transformation_earlier_value_transformation",
                    Columns = [TransformationId],
                    ReferencedTable = DataTransformationRegistry.Transformations,
                    ReferencedColumns = [new SqlColumnName("id")],
                },
            ],
        },
    ];

    /// <summary>The command that records that the table of a transformation holds rows loaded with an earlier value of a variable.</summary>
    public static InsertRowsCommand MarkEarlierValue(DataTransformationEarlierValue earlier) => new(
        EarlierValues,
        [TransformationId, Variable, Kind, Value, ChangedAt],
        [[earlier.TransformationId, earlier.Variable, earlier.Kind.ToString(), earlier.Value, earlier.ChangedAt]]);

    /// <summary>
    /// The command that removes what says the table of a transformation holds rows loaded with
    /// earlier values, for a table that is loaded whole, cleared, or going. It does nothing
    /// when nothing says so.
    /// </summary>
    public static DeleteRowsCommand DeleteEarlierValues(string transformationId) =>
        new(EarlierValues) { Filters = OfTransformation(transformationId) };

    /// <summary>The earlier value a row of the table records. A kind this version does not know is read as text.</summary>
    public static DataTransformationEarlierValue ToEarlierValue(RegistryRow row) => new(
        row.Text(TransformationId),
        row.Text(Variable),
        Enum.TryParse<EnvironmentVariableKind>(row.Text(Kind), out var kind) && Enum.IsDefined(kind)
            ? kind
            : EnvironmentVariableKind.Text,
        (string?)row[Value] ?? "",
        (DateTimeOffset)row[ChangedAt]!);

    /// <summary>Whether the database has the table of earlier values, which one that was set up before it lacks.</summary>
    public static Task<bool> KeepsEarlierValuesAsync(
        ISqlDbController sql, SqlContext? context, CancellationToken cancellationToken) =>
        sql.QueryAsync(new ObjectExistsQuery(EarlierValues, SqlObjectKind.Table), context, cancellationToken);

    private static SqlColumn Text(SqlColumnName name, int maxLength, bool isNullable = false) =>
        new() { Name = name, DataKind = SqlDataKind.String, MaxLength = maxLength, IsNullable = isNullable };

    // Writing rows

    /// <summary>
    /// The command that shares the lock of refresh runs for the rest of the batch it is in:
    /// the first command of a batch that registers or removes a transformation. It fails,
    /// and the batch with it, while a run holds the lock.
    /// </summary>
    public static ShareLockCommand ShareLock() => new(
        Lock, "A refresh is running. No transformation can be registered, changed, or removed until it has ended.");

    /// <summary>The commands that record a run that starts, and its executions, the run first.</summary>
    public static IEnumerable<ISqlCommand> Start(DataRefreshRun run)
    {
        yield return new InsertRowsCommand(
            Runs,
            [Id, Scope, RequestedBy, Comment, Status, StartedAt, CompletedAt],
            [[
                run.Id, run.Scope.ToString(), run.RequestedBy, run.Comment, run.Status.ToString(),
                run.StartedAt, run.CompletedAt,
            ]]);
        yield return new InsertRowsCommand(RunTypes, [RunId, Type], [[run.Id, run.Type.ToString()]]);

        var executions = run.Executions
            .Select(execution => (IReadOnlyList<object?>)
            [
                execution.Id,
                execution.RunId,
                execution.RunStartedAt,
                execution.TransformationId,
                execution.Position,
                execution.Requested,
                execution.Revision,
                execution.Status.ToString(),
                execution.StartedAt,
                execution.CompletedAt,
                execution.Reason,
                execution.RowsRead,
                execution.RowsAdded,
                execution.RowsChanged,
                execution.RowsDeleted,
                execution.RowsBefore,
                execution.RowsAfter,
            ])
            .ToArray();
        foreach (var chunk in executions.Chunk(InsertRowsCommand.MaxRows))
        {
            yield return new InsertRowsCommand(
                Executions,
                [
                    Id, RunId, RunStartedAt, TransformationId, Position, Requested, Revision, Status, StartedAt,
                    CompletedAt, Reason, RowsRead, RowsAdded, RowsChanged, RowsDeleted, RowsBefore, RowsAfter,
                ],
                chunk);
        }
    }

    /// <summary>
    /// The command that records that the turn of an execution has come. It fails when the
    /// execution is no longer waiting, which it is not once its run has been taken for
    /// interrupted.
    /// </summary>
    public static UpdateRowsCommand StartExecution(Guid executionId, DateTimeOffset startedAt) => new(
        Executions,
        [new SqlColumnValue(Status, nameof(DataRefreshStatus.Running)), new SqlColumnValue(StartedAt, startedAt)])
    {
        Filters = [Is(Id, executionId), StatusIs(DataRefreshStatus.Pending)],
        ExpectedRowCount = 1,
    };

    /// <summary>
    /// The command that records that an execution published its rows, for the batch that
    /// publishes them. It fails, and the batch with it, when the execution is no longer
    /// recorded as running, so that rows are never published for an execution that says
    /// something else.
    /// </summary>
    /// <param name="executionId">The execution.</param>
    /// <param name="completedAt">When its rows were published.</param>
    /// <param name="counts">What the load said it read, added, changed, and deleted, when it said.</param>
    /// <param name="rowsBefore">How many rows the table held before it was loaded.</param>
    /// <param name="rowsAfter">How many rows it holds now.</param>
    public static UpdateRowsCommand Succeed(
        Guid executionId,
        DateTimeOffset completedAt,
        SqlLoadCounts? counts,
        long rowsBefore,
        long rowsAfter) => new(
        Executions,
        [
            new SqlColumnValue(Status, nameof(DataRefreshStatus.Succeeded)),
            new SqlColumnValue(CompletedAt, completedAt),
            new SqlColumnValue(RowsRead, counts?.Read),
            new SqlColumnValue(RowsAdded, counts?.Added),
            new SqlColumnValue(RowsChanged, counts?.Changed),
            new SqlColumnValue(RowsDeleted, counts?.Deleted),
            new SqlColumnValue(RowsBefore, rowsBefore),
            new SqlColumnValue(RowsAfter, rowsAfter),
        ])
    {
        Filters = [Is(Id, executionId), StatusIs(DataRefreshStatus.Running)],
        ExpectedRowCount = 1,
    };

    /// <summary>
    /// The command that records which load an execution runs, and why it reloads when its run
    /// was asked to refresh incrementally. Recording it again changes nothing, so it can be
    /// recorded with the rows it publishes and again when those were undone.
    /// </summary>
    public static UpsertRowsCommand RecordLoad(
        DataRefreshExecution execution, DataRefreshType load, DataRefreshReloadReason? reloadReason) => new(
        ExecutionLoads,
        [ExecutionId, RunId, RunStartedAt, TransformationId, Load, ReloadReason],
        [[
            execution.Id, execution.RunId, execution.RunStartedAt, execution.TransformationId, load.ToString(),
            reloadReason?.ToString(),
        ]]);

    /// <summary>
    /// The command that records how an execution that did not publish ended. It changes an
    /// execution that is still recorded as running and no other, so that one that was
    /// recorded as published stays so.
    /// </summary>
    /// <param name="executionId">The execution.</param>
    /// <param name="status">How it ended.</param>
    /// <param name="completedAt">When it ended.</param>
    /// <param name="reason">Why it did not publish.</param>
    /// <param name="rowsBefore">
    /// How many rows the table held when the execution looked, which is what it still holds,
    /// or null when the execution did not get that far.
    /// </param>
    public static UpdateRowsCommand Finish(
        Guid executionId, DataRefreshStatus status, DateTimeOffset completedAt, string? reason, long? rowsBefore) => new(
        Executions,
        [
            new SqlColumnValue(Status, status.ToString()),
            new SqlColumnValue(CompletedAt, completedAt),
            new SqlColumnValue(Reason, reason),
            new SqlColumnValue(RowsBefore, rowsBefore),
        ])
    {
        Filters = [Is(Id, executionId), StatusIs(DataRefreshStatus.Running)],
    };

    /// <summary>
    /// The command that records that an execution will not start, as skipped or as
    /// cancelled, with the reason. It changes an execution that is still waiting and no other.
    /// </summary>
    public static UpdateRowsCommand PassOver(
        Guid executionId, DataRefreshStatus status, DateTimeOffset completedAt, string reason) => new(
        Executions,
        [
            new SqlColumnValue(Status, status.ToString()),
            new SqlColumnValue(CompletedAt, completedAt),
            new SqlColumnValue(Reason, reason),
        ])
    {
        Filters = [Is(Id, executionId), StatusIs(DataRefreshStatus.Pending)],
    };

    /// <summary>
    /// The command that records, with the execution that published a transformation's rows,
    /// how its validations went when they were checked against those rows.
    /// </summary>
    /// <param name="executionId">The execution.</param>
    /// <param name="summary">How the validations went. Every one of them was checked.</param>
    public static UpdateRowsCommand RecordValidations(Guid executionId, DataValidationSummary summary) => new(
        Executions,
        [
            new SqlColumnValue(Validations, summary.Total),
            new SqlColumnValue(ValidationWarnings, summary.Warnings),
            new SqlColumnValue(ValidationErrors, summary.Errors),
        ])
    {
        Filters = [Is(Id, executionId)],
    };

    /// <summary>
    /// The command that records how a run ended. It changes a run that is still recorded as
    /// running and no other, so that one that was taken for interrupted stays so.
    /// </summary>
    public static UpdateRowsCommand FinishRun(Guid runId, DataRefreshStatus status, DateTimeOffset completedAt) => new(
        Runs, [new SqlColumnValue(Status, status.ToString()), new SqlColumnValue(CompletedAt, completedAt)])
    {
        Filters = [Is(Id, runId), StatusIs(DataRefreshStatus.Running)],
    };

    /// <summary>
    /// The commands that record every run that is recorded as running as interrupted, with
    /// its executions that had not ended. They are for one who holds <see cref="Lock"/>, and
    /// so knows that no run is running.
    /// </summary>
    public static IEnumerable<ISqlCommand> Interrupt(DateTimeOffset at)
    {
        yield return new UpdateRowsCommand(
            Executions,
            [
                new SqlColumnValue(Status, nameof(DataRefreshStatus.Interrupted)),
                new SqlColumnValue(CompletedAt, at),
                new SqlColumnValue(Reason, "The host that ran it stopped before it ended, so it published nothing."),
            ])
        {
            Filters = [StatusIs(DataRefreshStatus.Running)],
        };
        yield return new UpdateRowsCommand(
            Executions,
            [
                new SqlColumnValue(Status, nameof(DataRefreshStatus.Interrupted)),
                new SqlColumnValue(CompletedAt, at),
                new SqlColumnValue(Reason, "The host that ran its run stopped before its turn came."),
            ])
        {
            Filters = [StatusIs(DataRefreshStatus.Pending)],
        };
        yield return new UpdateRowsCommand(
            Runs,
            [new SqlColumnValue(Status, nameof(DataRefreshStatus.Interrupted)), new SqlColumnValue(CompletedAt, at)])
        {
            Filters = [StatusIs(DataRefreshStatus.Running)],
        };
    }

    /// <summary>The command that records that a run was asked to stop. Asking again changes nothing but when and by whom.</summary>
    public static UpsertRowsCommand RequestCancel(Guid runId, DateTimeOffset at, string? by) =>
        new(CancelRequests, [RunId, RequestedAt, RequestedBy], [[runId, at, by]]);

    /// <summary>The command that records what the table of a transformation holds now, in place of what it held before.</summary>
    public static UpsertRowsCommand Publish(DataTransformationPublication publication) => new(
        Publications,
        [TransformationId, Revision, ExecutionId, PublishedAt, RowCount],
        [[
            publication.TransformationId, publication.Revision, publication.ExecutionId, publication.PublishedAt,
            publication.RowCount,
        ]]);

    /// <summary>
    /// The command that removes the record of what the table of a transformation holds, for a
    /// transformation whose table is going. It does nothing when there is no such record.
    /// </summary>
    public static DeleteRowsCommand DeletePublication(string transformationId) =>
        new(Publications) { Filters = OfTransformation(transformationId) };

    // Reading rows

    /// <summary>Checks that the database has these tables, which setting it up creates.</summary>
    /// <exception cref="DatabaseNotSetUpException">One of the tables is missing.</exception>
    public static Task RequireAsync(ISqlDbController sql, SqlContext? context, CancellationToken cancellationToken) =>
        AbcDwDatabase.RequireTablesAsync(sql, Tables.Select(table => table.Name), context, cancellationToken);

    /// <summary>The filter that finds one run, or one execution.</summary>
    public static SqlFilter[] IdIs(Guid id) => [Is(Id, id)];

    /// <summary>The filter that finds the executions of one run.</summary>
    public static SqlFilter[] OfRun(Guid runId) => [Is(RunId, runId)];

    /// <summary>The filter that finds what the table of one transformation holds.</summary>
    public static SqlFilter[] OfTransformation(string transformationId) =>
        [new SqlFilter(TransformationId, SqlFilterOperator.Equal, transformationId)];

    /// <summary>
    /// The filter that finds the executions of one transformation in runs that started no
    /// earlier than a moment: the one it was registered at, so that what a transformation of
    /// the same ID did before it was removed is not taken for its own.
    /// </summary>
    public static SqlFilter[] OfTransformationSince(string transformationId, DateTimeOffset since) =>
    [
        new SqlFilter(TransformationId, SqlFilterOperator.Equal, transformationId),
        new SqlFilter(RunStartedAt, SqlFilterOperator.GreaterThanOrEqual, since),
    ];

    /// <summary>The filter that finds the runs that are recorded as running.</summary>
    public static SqlFilter[] StillRunning { get; } = [StatusIs(DataRefreshStatus.Running)];

    /// <summary>The order runs are listed in: the newest first.</summary>
    public static SqlSort[] NewestRunFirst { get; } = [new(StartedAt, Descending: true)];

    /// <summary>The order the executions of a transformation are listed in: the one of the newest run first.</summary>
    public static SqlSort[] NewestExecutionFirst { get; } = [new(RunStartedAt, Descending: true)];

    /// <summary>The order the executions of a run are read in: the order they ran in.</summary>
    public static SqlSort[] RunOrder { get; } = [new(Position)];

    /// <summary>The ID of the run a row of the run table records.</summary>
    public static Guid RunIdOf(RegistryRow run) => (Guid)run[Id]!;

    /// <summary>
    /// The run a row of the run table records, with the executions that belong to it, the row
    /// that says how it was asked to refresh, when it has one, and the rows that say which load
    /// its executions ran.
    /// </summary>
    public static DataRefreshRun ToRun(
        RegistryRow row,
        IEnumerable<RegistryRow> executions,
        DateTimeOffset? cancelRequestedAt,
        RegistryRow? type = null,
        IEnumerable<RegistryRow>? loads = null) => new(
        (Guid)row[Id]!,
        Enum.Parse<DataRefreshScope>(row.Text(Scope)),
        (string?)row[RequestedBy],
        (string?)row[Comment],
        Enum.Parse<DataRefreshStatus>(row.Text(Status)),
        (DateTimeOffset)row[StartedAt]!,
        (DateTimeOffset?)row[CompletedAt],
        cancelRequestedAt,
        ToExecutions(executions, loads ?? []))
    {
        Type = type is null ? DataRefreshType.Reload : Enum.Parse<DataRefreshType>(type.Text(Type)),
    };

    /// <summary>The executions that rows of the execution table record, each with the row that says which load it ran, when it has one.</summary>
    public static IReadOnlyList<DataRefreshExecution> ToExecutions(IEnumerable<RegistryRow> executions, IEnumerable<RegistryRow> loads)
    {
        var loadOf = loads.ToDictionary(load => (Guid)load[ExecutionId]!);
        return executions
            .Select(row => ToExecution(row) is var execution && loadOf.TryGetValue(execution.Id, out var load)
                ? execution with
                {
                    Load = Enum.Parse<DataRefreshType>(load.Text(Load)),
                    ReloadReason = load[ReloadReason] is string reason ? Enum.Parse<DataRefreshReloadReason>(reason) : null,
                }
                : execution)
            .ToArray();
    }

    /// <summary>
    /// The filter that finds the rows that say which load the executions of one transformation
    /// ran, in runs that started between two moments, both included.
    /// </summary>
    public static SqlFilter[] LoadsOfTransformationBetween(string transformationId, DateTimeOffset from, DateTimeOffset to) =>
    [
        new SqlFilter(TransformationId, SqlFilterOperator.Equal, transformationId),
        new SqlFilter(RunStartedAt, SqlFilterOperator.GreaterThanOrEqual, from),
        new SqlFilter(RunStartedAt, SqlFilterOperator.LessThanOrEqual, to),
    ];

    /// <summary>When a row of the table of cancel requests says its run was asked to stop.</summary>
    public static DateTimeOffset CancelRequestedAt(RegistryRow request) => (DateTimeOffset)request[RequestedAt]!;

    /// <summary>The execution a row of the execution table records.</summary>
    public static DataRefreshExecution ToExecution(RegistryRow row) => new(
        (Guid)row[Id]!,
        (Guid)row[RunId]!,
        (DateTimeOffset)row[RunStartedAt]!,
        row.Text(TransformationId),
        (int)row[Position]!,
        (bool)row[Requested]!,
        (int)row[Revision]!,
        Enum.Parse<DataRefreshStatus>(row.Text(Status)),
        (DateTimeOffset?)row[StartedAt],
        (DateTimeOffset?)row[CompletedAt],
        (string?)row[Reason],
        (long?)row[RowsRead],
        (long?)row[RowsAdded],
        (long?)row[RowsChanged],
        (long?)row[RowsDeleted],
        (long?)row[RowsBefore],
        (long?)row[RowsAfter],
        (int?)row[Validations],
        (int?)row[ValidationWarnings],
        (int?)row[ValidationErrors]);

    /// <summary>What a row of the publication table says the table of a transformation holds.</summary>
    public static DataTransformationPublication ToPublication(RegistryRow row) => new(
        row.Text(TransformationId),
        (int)row[Revision]!,
        (Guid)row[ExecutionId]!,
        (DateTimeOffset)row[PublishedAt]!,
        (long)row[RowCount]!);

    private static SqlFilter Is(SqlColumnName column, Guid value) => new(column, SqlFilterOperator.Equal, value);

    private static SqlFilter StatusIs(DataRefreshStatus status) => new(Status, SqlFilterOperator.Equal, status.ToString());
}
