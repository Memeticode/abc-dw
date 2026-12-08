namespace AbcDw;

/// <summary>
/// One refresh that was asked for: what was asked, by whom and why, when it ran, how it
/// ended, and the execution of each transformation it covered.
/// </summary>
/// <param name="Id">The run's ID, which the host gives it. A later run has a later ID.</param>
/// <param name="Scope">What was asked to be refreshed.</param>
/// <param name="Reload">
/// Whether each table was emptied before it was loaded, in the same transaction, so that it
/// holds exactly what its input returned and no row from an earlier load.
/// </param>
/// <param name="RequestedBy">Who asked for the refresh. Null when that was not known.</param>
/// <param name="Comment">Why it was asked for, in the user's words. Null when no reason was given.</param>
/// <param name="Status">How the run stands.</param>
/// <param name="StartedAt">When the run started.</param>
/// <param name="CompletedAt">When the run ended. Null while it runs.</param>
/// <param name="Executions">The execution of each transformation the run covered, in the order they ran.</param>
/// <remarks>
/// A run is not one transaction. Each transformation is published in a transaction of its
/// own, so that one that fails leaves the others, and what it had published before, as they are.
/// </remarks>
public sealed record DataRefreshRun(
    Guid Id,
    DataRefreshScope Scope,
    bool Reload,
    string? RequestedBy,
    string? Comment,
    DataRefreshStatus Status,
    DateTimeOffset StartedAt,
    DateTimeOffset? CompletedAt,
    IReadOnlyList<DataRefreshExecution> Executions);

/// <summary>What one transformation did in a refresh run.</summary>
/// <param name="Id">The execution's ID, which the host gives it.</param>
/// <param name="RunId">The run the execution is part of.</param>
/// <param name="TransformationId">The transformation. It is kept after the transformation is removed.</param>
/// <param name="Position">The execution's place in its run, from 0.</param>
/// <param name="Requested">
/// True when the transformation is one the run was asked to refresh, and false when it was
/// refreshed because one that was asked for reads it.
/// </param>
/// <param name="Revision">The revision of the transformation's definition that was executed.</param>
/// <param name="Status">How the execution stands.</param>
/// <param name="StartedAt">When the execution started. Null for one that has not started.</param>
/// <param name="CompletedAt">When the execution ended. Null for one that has not ended.</param>
/// <param name="Reason">Why the execution did not succeed, in words. Null for one that succeeded or still runs.</param>
/// <param name="RowsRead">How many rows the input returned. Null when the load did not get that far or did not say.</param>
/// <param name="RowsAdded">How many rows were added to the table. Null like <paramref name="RowsRead"/>.</param>
/// <param name="RowsChanged">
/// How many rows of the table were given other values. A row that was already there with the
/// same values counts as neither added nor changed. Null like <paramref name="RowsRead"/>.
/// </param>
/// <remarks>
/// An execution that succeeded was recorded as such in the transaction that published the
/// rows, so it says so exactly when the rows are there. One that did not succeed was recorded
/// after its transaction was undone.
/// </remarks>
public sealed record DataRefreshExecution(
    Guid Id,
    Guid RunId,
    string TransformationId,
    int Position,
    bool Requested,
    int Revision,
    DataRefreshStatus Status,
    DateTimeOffset? StartedAt,
    DateTimeOffset? CompletedAt,
    string? Reason,
    long? RowsRead,
    long? RowsAdded,
    long? RowsChanged);

/// <summary>How a refresh run, or the execution of one transformation in it, stands.</summary>
public enum DataRefreshStatus
{
    /// <summary>It has started and has not ended.</summary>
    Running,

    /// <summary>It ended, and what it was to publish is published.</summary>
    Succeeded,

    /// <summary>It ended without publishing. What was published before is as it was.</summary>
    Failed,

    /// <summary>It was stopped on request before it ended. What was published before is as it was.</summary>
    Cancelled,
}

/// <summary>What a refresh run was asked to refresh.</summary>
public enum DataRefreshScope
{
    /// <summary>One transformation, from what the tables it reads hold at that moment.</summary>
    One,
}

/// <summary>
/// What the table of a transformation holds: the outcome of the last refresh of it that
/// succeeded.
/// </summary>
/// <param name="TransformationId">The transformation.</param>
/// <param name="Revision">The revision of the definition that produced the rows.</param>
/// <param name="ExecutionId">The execution that published them.</param>
/// <param name="PublishedAt">
/// When they were published. It is when the table was last brought up to date with its input,
/// not when what the input reads was last changed.
/// </param>
/// <param name="RowCount">How many rows the table held when they were published.</param>
/// <remarks>
/// It is written in the transaction that publishes the rows, so the two always agree, and a
/// refresh that fails leaves it as it was.
/// </remarks>
public sealed record DataTransformationPublication(
    string TransformationId, int Revision, Guid ExecutionId, DateTimeOffset PublishedAt, long RowCount);

/// <summary>How a registered transformation stands: what its table holds, and what happened when it was last refreshed.</summary>
/// <param name="Publication">What its table holds. Null for a transformation that has never been published, whose table is empty.</param>
/// <param name="LatestExecution">
/// Its latest execution, which need not be the one that published what the table holds: a
/// refresh that failed since leaves the publication as it was. Null when it has never been refreshed.
/// </param>
public sealed record DataTransformationState(
    DataTransformationPublication? Publication, DataRefreshExecution? LatestExecution);

/// <summary>One page of the runs, or of the executions, that were recorded, the newest first.</summary>
/// <param name="Items">The runs or executions on this page.</param>
/// <param name="TotalCount">How many there are in all.</param>
public sealed record DataRefreshPage<T>(IReadOnlyList<T> Items, long TotalCount);
