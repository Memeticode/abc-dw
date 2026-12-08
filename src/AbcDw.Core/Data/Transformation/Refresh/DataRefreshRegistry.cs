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

    private static readonly SqlColumnName Id = new("id");
    private static readonly SqlColumnName Scope = new("scope");
    private static readonly SqlColumnName Reload = new("reload");
    private static readonly SqlColumnName RequestedBy = new("requested_by");
    private static readonly SqlColumnName Comment = new("comment");
    private static readonly SqlColumnName Status = new("status");
    private static readonly SqlColumnName StartedAt = new("started_at");
    private static readonly SqlColumnName CompletedAt = new("completed_at");
    private static readonly SqlColumnName RunId = new("run_id");
    private static readonly SqlColumnName TransformationId = new("transformation_id");
    private static readonly SqlColumnName Position = new("position");
    private static readonly SqlColumnName Requested = new("requested");
    private static readonly SqlColumnName Revision = new("revision");
    private static readonly SqlColumnName Reason = new("reason");
    private static readonly SqlColumnName RowsRead = new("rows_read");
    private static readonly SqlColumnName RowsAdded = new("rows_added");
    private static readonly SqlColumnName RowsChanged = new("rows_changed");
    private static readonly SqlColumnName ExecutionId = new("execution_id");
    private static readonly SqlColumnName PublishedAt = new("published_at");
    private static readonly SqlColumnName RowCount = new("row_count");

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
                new SqlColumn { Name = Reload, DataKind = SqlDataKind.Boolean, IsNullable = false },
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
                    KeyColumns = [new SqlSort(TransformationId), new SqlSort(StartedAt)],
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
    ];

    private static SqlColumn Text(SqlColumnName name, int maxLength, bool isNullable = false) =>
        new() { Name = name, DataKind = SqlDataKind.String, MaxLength = maxLength, IsNullable = isNullable };

    // Writing rows

    /// <summary>The commands that record a run that starts, and its executions, the run first.</summary>
    public static IEnumerable<ISqlCommand> Start(DataRefreshRun run)
    {
        yield return new InsertRowsCommand(
            Runs,
            [Id, Scope, Reload, RequestedBy, Comment, Status, StartedAt, CompletedAt],
            [[
                run.Id, run.Scope.ToString(), run.Reload, run.RequestedBy, run.Comment, run.Status.ToString(),
                run.StartedAt, run.CompletedAt,
            ]]);

        var executions = run.Executions
            .Select(execution => (IReadOnlyList<object?>)
            [
                execution.Id,
                execution.RunId,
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
            ])
            .ToArray();
        foreach (var chunk in executions.Chunk(InsertRowsCommand.MaxRows))
        {
            yield return new InsertRowsCommand(
                Executions,
                [
                    Id, RunId, TransformationId, Position, Requested, Revision, Status, StartedAt, CompletedAt, Reason,
                    RowsRead, RowsAdded, RowsChanged,
                ],
                chunk);
        }
    }

    /// <summary>
    /// The command that records how an execution ended. It changes an execution that is still
    /// recorded as running and no other, so that one that was recorded as published stays so.
    /// </summary>
    public static UpdateRowsCommand Finish(
        Guid executionId, DataRefreshStatus status, DateTimeOffset completedAt, string? reason, SqlLoadCounts? counts) => new(
        Executions,
        [
            new SqlColumnValue(Status, status.ToString()),
            new SqlColumnValue(CompletedAt, completedAt),
            new SqlColumnValue(Reason, reason),
            new SqlColumnValue(RowsRead, counts?.Read),
            new SqlColumnValue(RowsAdded, counts?.Added),
            new SqlColumnValue(RowsChanged, counts?.Changed),
        ])
    {
        Filters = [Is(Id, executionId), new SqlFilter(Status, SqlFilterOperator.Equal, nameof(DataRefreshStatus.Running))],
    };

    /// <summary>The command that records how a run ended.</summary>
    public static UpdateRowsCommand FinishRun(Guid runId, DataRefreshStatus status, DateTimeOffset completedAt) => new(
        Runs, [new SqlColumnValue(Status, status.ToString()), new SqlColumnValue(CompletedAt, completedAt)])
    {
        Filters = [Is(Id, runId)],
        ExpectedRowCount = 1,
    };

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
    /// The filter that finds the executions of one transformation that started no earlier
    /// than a moment: the one it was registered at, so that what a transformation of the same
    /// ID did before it was removed is not taken for its own.
    /// </summary>
    public static SqlFilter[] OfTransformationSince(string transformationId, DateTimeOffset since) =>
    [
        new SqlFilter(TransformationId, SqlFilterOperator.Equal, transformationId),
        new SqlFilter(StartedAt, SqlFilterOperator.GreaterThanOrEqual, since),
    ];

    /// <summary>The order runs and executions are listed in: the newest first.</summary>
    public static SqlSort[] NewestFirst { get; } = [new(StartedAt, Descending: true)];

    /// <summary>The order the executions of a run are read in: the order they ran in.</summary>
    public static SqlSort[] RunOrder { get; } = [new(Position)];

    /// <summary>The ID of the run a row of the run table records.</summary>
    public static Guid RunIdOf(RegistryRow run) => (Guid)run[Id]!;

    /// <summary>The run a row of the run table records, with the executions that belong to it.</summary>
    public static DataRefreshRun ToRun(RegistryRow row, IEnumerable<RegistryRow> executions) => new(
        (Guid)row[Id]!,
        Enum.Parse<DataRefreshScope>(row.Text(Scope)),
        (bool)row[Reload]!,
        (string?)row[RequestedBy],
        (string?)row[Comment],
        Enum.Parse<DataRefreshStatus>(row.Text(Status)),
        (DateTimeOffset)row[StartedAt]!,
        (DateTimeOffset?)row[CompletedAt],
        executions.Select(ToExecution).ToArray());

    /// <summary>The execution a row of the execution table records.</summary>
    public static DataRefreshExecution ToExecution(RegistryRow row) => new(
        (Guid)row[Id]!,
        (Guid)row[RunId]!,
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
        (long?)row[RowsChanged]);

    /// <summary>What a row of the publication table says the table of a transformation holds.</summary>
    public static DataTransformationPublication ToPublication(RegistryRow row) => new(
        row.Text(TransformationId),
        (int)row[Revision]!,
        (Guid)row[ExecutionId]!,
        (DateTimeOffset)row[PublishedAt]!,
        (long)row[RowCount]!);

    private static SqlFilter Is(SqlColumnName column, Guid value) => new(column, SqlFilterOperator.Equal, value);
}
