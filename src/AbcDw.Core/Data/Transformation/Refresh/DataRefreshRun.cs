namespace AbcDw;

/// <summary>
/// One refresh that was asked for: what was asked, by whom and why, when it ran, how it
/// ended, and the execution of each transformation it covered.
/// </summary>
/// <remarks>
/// The run itself is what was asked, and its executions are what came of it: one for each
/// transformation it covered, each saying what happened to that transformation's table.
/// </remarks>
/// <param name="Id">The run's ID, which the host gives it. A later run has a later ID.</param>
/// <param name="Scope">What was asked to be refreshed.</param>
/// <param name="RequestedBy">Who asked for the refresh. Null when that was not known.</param>
/// <param name="Comment">Why it was asked for, in the user's words. Null when no reason was given.</param>
/// <param name="Status">How the run stands.</param>
/// <param name="StartedAt">When the run started.</param>
/// <param name="CompletedAt">When the run ended. Null while it runs.</param>
/// <param name="CancelRequestedAt">
/// When the run was asked to stop, by whichever process. Null when it was not. A run that is
/// still running then has yet to see the request.
/// </param>
/// <param name="Executions">The execution of each transformation the run covers, in the order they run in.</param>
/// <remarks>
/// <para>
/// A run is not one transaction. Each transformation is published in a transaction of its
/// own, so that one that fails leaves the others, and what it had published before, as they are.
/// </para>
/// <para>
/// The transformations of a run are refreshed one after another, each after the ones it
/// reads. One that reads a transformation of the run that did not succeed is skipped, and
/// the ones that have nothing to do with it are refreshed all the same.
/// </para>
/// </remarks>
public sealed record DataRefreshRun(
    Guid Id,
    DataRefreshScope Scope,
    string? RequestedBy,
    string? Comment,
    DataRefreshStatus Status,
    DateTimeOffset StartedAt,
    DateTimeOffset? CompletedAt,
    DateTimeOffset? CancelRequestedAt,
    IReadOnlyList<DataRefreshExecution> Executions)
{
    /// <summary>
    /// How the run was asked to bring its tables up to date: by a reload, or incrementally.
    /// It is what was asked for the run as a whole. What each transformation of it did is told
    /// by <see cref="DataRefreshExecution.Load"/>, since a transformation that cannot be
    /// refreshed incrementally is reloaded in an incremental run. A run that was recorded
    /// before the two were told apart was a reload.
    /// </summary>
    public DataRefreshType Type { get; init; } = DataRefreshType.Reload;

    /// <summary>
    /// How many of the transformations the run covers: all when it covers every transformation
    /// there was, single when it covers one transformation that was asked for, and some when
    /// it covers several but not all.
    /// </summary>
    /// <remarks>
    /// It is worked out from the run's scope and from how many transformations it covers, and
    /// recorded nowhere by itself. So one transformation that was asked for with what it reads
    /// makes a run of a single one when it reads no other transformation, of some when it reads
    /// some, and of all when what it reads is all the others there are.
    /// </remarks>
    public DataRefreshCoverage Coverage => Scope is DataRefreshScope.All
        ? DataRefreshCoverage.All
        : Executions.Count > 1 ? DataRefreshCoverage.Some : DataRefreshCoverage.Single;

    /// <summary>
    /// What the run came to, at a glance: how many transformations ended in which way, how
    /// their validations went taken together, and which there is something to say about. Of
    /// a run that is still going on, what has come of it so far.
    /// </summary>
    public DataRefreshSummary Summary => DataRefreshSummary.Of(Executions);
}

/// <summary>What one transformation did in a refresh run.</summary>
/// <param name="Id">The execution's ID, which the host gives it.</param>
/// <param name="RunId">The run the execution is part of.</param>
/// <param name="RunStartedAt">
/// When that run started. The executions of a transformation are listed by it, so that one
/// that never started has its place among them.
/// </param>
/// <param name="TransformationId">The transformation. It is kept after the transformation is removed.</param>
/// <param name="Position">The execution's place in its run, from 0.</param>
/// <param name="Requested">
/// True when the transformation is one the run was asked to refresh, and false when it is
/// part of the run because one that was asked for reads it.
/// </param>
/// <param name="Revision">The revision of the transformation's definition that the run was planned with.</param>
/// <param name="Status">How the execution stands.</param>
/// <param name="StartedAt">When the execution started. Null for one that has not started, or never did.</param>
/// <param name="CompletedAt">When the execution ended. Null for one that has not ended.</param>
/// <param name="Reason">
/// Why the execution did not succeed, in words. Null for one that succeeded, still runs, or
/// waits its turn.
/// </param>
/// <param name="RowsRead">How many rows the input returned. Null when the load did not get that far or did not say.</param>
/// <param name="RowsAdded">How many rows were added to the table. Null like <paramref name="RowsRead"/>.</param>
/// <param name="RowsChanged">
/// How many rows of the table were given other values. A row that was already there with the
/// same values counts as neither added nor changed. Null like <paramref name="RowsRead"/>.
/// </param>
/// <param name="RowsDeleted">
/// How many rows of the table were deleted, because the input no longer returned a row with
/// their merge key. Null like <paramref name="RowsRead"/>.
/// </param>
/// <param name="RowsBefore">
/// How many rows the table held when the execution's turn came, before anything was
/// loaded. Null for an execution that did not get as far as counting them: one that was
/// skipped, never started, or was stopped before it looked at its table.
/// </param>
/// <param name="RowsAfter">
/// How many rows the table held when the execution published its rows. Null for an execution
/// that published nothing, whose table still holds what it held before.
/// </param>
/// <param name="Validations">
/// How many validations the transformation had when they were checked against the rows the
/// execution published: 0 for a transformation without any. Null for an execution that
/// published nothing, and for one whose validations have not all been checked: they are still
/// being checked, or the run was stopped before they all were.
/// </param>
/// <param name="ValidationWarnings">
/// How many of them of severity <see cref="DataValidationSeverity.Warning"/> did not pass:
/// they failed, or could not be checked. Null like <paramref name="Validations"/>.
/// </param>
/// <param name="ValidationErrors">
/// How many of them of severity <see cref="DataValidationSeverity.Error"/> did not pass. Null
/// like <paramref name="Validations"/>.
/// </param>
/// <remarks>
/// <para>
/// An execution that succeeded was recorded as such in the transaction that published the
/// rows, so it says so exactly when the rows are there. One that did not succeed was recorded
/// after its transaction was undone.
/// </para>
/// <para>
/// The validations are checked once the rows are published, and what they find changes
/// nothing about the execution: it succeeded, and its rows stay published. The numbers are
/// what was found then. How a validation stands now is told by
/// <see cref="DataValidationController"/>.
/// </para>
/// <para>
/// A load adds rows, changes rows, and deletes the rows the input no longer returns. So the
/// table holds as many rows afterwards as before, with as many more as were added and as
/// many fewer as were deleted.
/// </para>
/// </remarks>
public sealed record DataRefreshExecution(
    Guid Id,
    Guid RunId,
    DateTimeOffset RunStartedAt,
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
    long? RowsChanged,
    long? RowsDeleted,
    long? RowsBefore,
    long? RowsAfter,
    int? Validations,
    int? ValidationWarnings,
    int? ValidationErrors)
{
    /// <summary>
    /// What the validations came to when they were checked against what the execution
    /// published. Null when they were not all checked, and for a transformation without any.
    /// </summary>
    /// <summary>
    /// Which load the execution ran, or was running when it ended without publishing: a reload,
    /// which leaves the table holding exactly what the full query returns, or an incremental
    /// one, which adds and changes the rows the incremental query returns and deletes none.
    /// Null for an execution that did not get as far as choosing, and for one that was recorded
    /// before the two were told apart, which was a reload.
    /// </summary>
    public DataRefreshType? Load { get; init; }

    /// <summary>
    /// Why the execution reloaded its table although its run was asked to refresh
    /// incrementally. Null when it did what its run was asked.
    /// </summary>
    public DataRefreshReloadReason? ReloadReason { get; init; }

    public DataValidationStatus? ValidationStatus => Validations is not { } total
        ? null
        : new DataValidationSummary(
            total,
            total - (ValidationWarnings ?? 0) - (ValidationErrors ?? 0),
            ValidationWarnings ?? 0,
            ValidationErrors ?? 0,
            NotChecked: 0).Status;
}

/// <summary>How a refresh run, or the execution of one transformation in it, stands.</summary>
/// <remarks>
/// A run is running, succeeded, failed, cancelled, or interrupted. It failed when one of its
/// executions did. Otherwise it was cancelled when one of them was, and succeeded when all did.
/// </remarks>
public enum DataRefreshStatus
{
    /// <summary>An execution whose turn in its run has not come.</summary>
    Pending,

    /// <summary>It has started and has not ended.</summary>
    Running,

    /// <summary>It ended, and what it was to publish is published.</summary>
    Succeeded,

    /// <summary>It ended without publishing. What was published before is as it was.</summary>
    Failed,

    /// <summary>
    /// An execution that was not started because a transformation it reads did not succeed in
    /// the same run. What was published before is as it was.
    /// </summary>
    Skipped,

    /// <summary>
    /// It was stopped on request before it ended, or, for an execution, before it started.
    /// What was published before is as it was.
    /// </summary>
    Cancelled,

    /// <summary>
    /// The host that ran it stopped before it ended. An execution that was running then
    /// published nothing, and one that was waiting never started.
    /// </summary>
    Interrupted,
}

/// <summary>The two ways a refresh brings the table of a transformation up to date.</summary>
public enum DataRefreshType
{
    /// <summary>
    /// The table is brought to exactly what the transformation's full query returns: rows are
    /// added, changed, and deleted. It is no emptying of the table: a row that stays keeps its
    /// place and its identity key.
    /// </summary>
    Reload,

    /// <summary>
    /// The rows the transformation's incremental query returns are added to the table or
    /// changed in it, and no row is deleted. It takes a transformation that has incremental
    /// SQL, whose table holds rows that its current definition published. Any other
    /// transformation of an incremental run is reloaded, and its execution says why.
    /// </summary>
    Incremental,
}

/// <summary>Why a transformation was reloaded in a run that was asked to refresh incrementally.</summary>
public enum DataRefreshReloadReason
{
    /// <summary>The transformation has no incremental SQL, so there is nothing else it can do.</summary>
    NoIncrementalSql,

    /// <summary>
    /// Its table held no rows: it was never refreshed, a change cleared it, or its input
    /// returned nothing so far. An incremental query that compares with what the table holds
    /// has nothing to compare with then.
    /// </summary>
    EmptyTable,

    /// <summary>
    /// The rows its table held were not published by its current definition: the definition
    /// was changed since, so rows that are in the table may no longer be what it returns.
    /// </summary>
    DefinitionChanged,
}

/// <summary>How many of the transformations a refresh run covers, going by what was asked and what that came to.</summary>
public enum DataRefreshCoverage
{
    /// <summary>
    /// Every registered transformation: because everything was asked for, however many that
    /// was, or because the several that were named came to all there were.
    /// </summary>
    All,

    /// <summary>
    /// Several transformations, and not all there were: the ones that were named, with every
    /// transformation they read where that was asked.
    /// </summary>
    Some,

    /// <summary>One transformation that was asked for by itself, also when it was the only one there was.</summary>
    Single,
}

/// <summary>What a refresh run was asked to refresh.</summary>
public enum DataRefreshScope
{
    /// <summary>The transformations that were asked for and no others, from what the tables they read hold at that moment.</summary>
    Selected,

    /// <summary>
    /// The transformations that were asked for and, before them, every transformation they
    /// read, directly or through others.
    /// </summary>
    SelectedWithUpstream,

    /// <summary>
    /// Every registered transformation. A run is recorded so when everything was asked for,
    /// and also when several transformations were named and they, with what they read or what
    /// reads them where that was asked, were all there were.
    /// </summary>
    All,

    /// <summary>
    /// The transformations that were asked for and, after them, every transformation that
    /// reads them, directly or through others. What those read beside them is read as it is.
    /// </summary>
    SelectedWithDownstream,

    /// <summary>
    /// The transformations that were asked for, every transformation they read before them, and
    /// every transformation that reads them after them, each directly or through others.
    /// </summary>
    SelectedWithUpstreamAndDownstream,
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

/// <summary>
/// That the table of a transformation holds rows that were loaded with an earlier value of an
/// environment variable its SQL names: the variable was given another value since the table
/// was last loaded whole.
/// </summary>
/// <param name="TransformationId">The transformation.</param>
/// <param name="Variable">The name of the variable.</param>
/// <param name="Kind">The kind of value the variable held then.</param>
/// <param name="Value">The value it had when the table was loaded, as it is written.</param>
/// <param name="ChangedAt">When the variable was given another value.</param>
/// <remarks>
/// The views of the transformation have the value the variable has now, so what a refresh
/// loads from then on is loaded with that. A reload brings every row of the table to it, and
/// takes this away. An incremental refresh adds and changes rows and leaves the others as they
/// were loaded, so this stays.
/// </remarks>
public sealed record DataTransformationEarlierValue(
    string TransformationId, string Variable, EnvironmentVariableKind Kind, string Value, DateTimeOffset ChangedAt);

/// <summary>How a registered transformation stands: what its table holds, and what happened when it was last refreshed.</summary>
/// <param name="Publication">What its table holds. Null for a transformation that has never been published, whose table is empty.</param>
/// <param name="LatestExecution">
/// Its latest execution, which need not be the one that published what the table holds: a
/// refresh that failed since leaves the publication as it was. Null when it has never been refreshed.
/// </param>
public sealed record DataTransformationState(
    DataTransformationPublication? Publication, DataRefreshExecution? LatestExecution)
{
    /// <summary>
    /// When a change cleared the table of the transformation, when no refresh of it has run
    /// since: the table is then empty, whatever the latest execution says. Null otherwise.
    /// </summary>
    public DataTransformationTableCleared? Cleared { get; init; }
}

/// <summary>That a change cleared the table of a transformation, because the table could not take it with its rows in it.</summary>
/// <param name="ByTransformationId">
/// The transformation that was changed: the one whose table it is, or one whose rows its rows
/// referred to, which cleared it with its own.
/// </param>
/// <param name="Sequence">The entry of that transformation's changes that cleared it.</param>
/// <param name="At">When.</param>
/// <param name="By">Who made the change, when that is known.</param>
public sealed record DataTransformationTableCleared(string ByTransformationId, int Sequence, DateTimeOffset At, string? By);

/// <summary>
/// One page of the runs, of the executions, or of the checks of a validation, that were
/// recorded, the newest first.
/// </summary>
/// <param name="Items">The runs, executions, or checks on this page.</param>
/// <param name="TotalCount">How many there are in all.</param>
public sealed record DataRefreshPage<T>(IReadOnlyList<T> Items, long TotalCount);
