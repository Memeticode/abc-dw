namespace AbcDw;

/// <summary>
/// The tables that record the validations, in the <see cref="Schema"/> schema: each
/// validation, every change that was made to it, the check of each that holds now, and every
/// check that was made. And how a row of each is written and read.
/// </summary>
/// <remarks>
/// <para>
/// A validation is recorded by its subject and its number. The subject is a kind and an ID and
/// no foreign key, so that the record takes validations of other kinds of thing as it is.
/// Whoever removes a subject removes its validations with it.
/// </para>
/// <para>
/// What a validation is meant to be is one table, with what it was before in a second, and
/// what checking found is the other two, which change with every check and are kept apart
/// from the definition.
/// </para>
/// <para>
/// The tables are AbcDw's own. They are created when the database is set up, as
/// <see cref="AbcDwDatabase"/> describes, and never on the way to adding something.
/// </para>
/// </remarks>
internal static class DataValidationRegistry
{
    public const string Schema = "validation_registry";

    public static readonly SqlObjectName Validations = new(Schema, "validation");
    public static readonly SqlObjectName Changes = new(Schema, "validation_change");
    public static readonly SqlObjectName Results = new(Schema, "validation_result");
    public static readonly SqlObjectName Checks = new(Schema, "validation_check");

    private static readonly SqlColumnName SubjectKind = new("subject_kind");
    private static readonly SqlColumnName SubjectId = new("subject_id");
    private static readonly SqlColumnName Number = new("number");
    private static readonly SqlColumnName Level = new("level");
    private static readonly SqlColumnName Severity = new("severity");
    private static readonly SqlColumnName Name = new("name");
    private static readonly SqlColumnName Description = new("description");
    private static readonly SqlColumnName Sql = new("sql");
    private static readonly SqlColumnName Revision = new("revision");
    private static readonly SqlColumnName CreatedAt = new("created_at");
    private static readonly SqlColumnName CreatedBy = new("created_by");
    private static readonly SqlColumnName ChangedAt = new("changed_at");
    private static readonly SqlColumnName ChangedBy = new("changed_by");
    private static readonly SqlColumnName RemovedAt = new("removed_at");
    private static readonly SqlColumnName RemovedBy = new("removed_by");
    private static readonly SqlColumnName Sequence = new("sequence");
    private static readonly SqlColumnName Kind = new("kind");
    private static readonly SqlColumnName Comment = new("comment");
    private static readonly SqlColumnName CheckId = new("check_id");
    private static readonly SqlColumnName Outcome = new("outcome");
    private static readonly SqlColumnName FailingRows = new("failing_rows");
    private static readonly SqlColumnName Reason = new("reason");
    private static readonly SqlColumnName CheckedAt = new("checked_at");
    private static readonly SqlColumnName CheckedBy = new("checked_by");
    private static readonly SqlColumnName ExecutionId = new("execution_id");
    private static readonly SqlColumnName DurationMs = new("duration_ms");

    /// <summary>The columns that say which validation a row is of, which are the key of two of the tables.</summary>
    private static readonly SqlColumnName[] ValidationKey = [SubjectKind, SubjectId, Number];

    /// <summary>The columns of an entry in the record of a validation's changes, in order.</summary>
    private static readonly SqlColumnName[] ChangeColumns =
    [
        SubjectKind, SubjectId, Number, Sequence, Kind, Severity, Name, Description, Sql, Revision, ChangedAt, ChangedBy,
        Comment,
    ];

    /// <summary>The columns of a check, as both tables that hold checks have them, in order.</summary>
    private static readonly SqlColumnName[] CheckColumns =
    [
        CheckId, SubjectKind, SubjectId, Number, Revision, Severity, Outcome, FailingRows, Reason, CheckedAt, CheckedBy,
        ExecutionId, DurationMs,
    ];

    /// <summary>The tables, each after the ones its foreign keys refer to.</summary>
    public static IReadOnlyList<SqlTable> Tables { get; } =
    [
        // What a validation is: what it checks, how much it matters, and its SQL. A validation
        // that was removed keeps its row, so that its number is not given to another.
        new SqlTable
        {
            Name = Validations,
            Columns =
            [
                Text(SubjectKind, 40),
                Text(SubjectId, DataValidationSubject.MaxIdLength),
                new SqlColumn { Name = Number, DataKind = SqlDataKind.Int32, IsNullable = false },
                Text(Level, 40),
                Text(Severity, 40),
                Text(Name, DataValidation.MaxNameLength),
                Text(Description, DataValidation.MaxDescriptionLength, isNullable: true),
                new SqlColumn { Name = Sql, DataKind = SqlDataKind.String, IsNullable = false },
                new SqlColumn { Name = Revision, DataKind = SqlDataKind.Int32, IsNullable = false },
                new SqlColumn { Name = CreatedAt, DataKind = SqlDataKind.DateTimeOffset, IsNullable = false },
                Text(CreatedBy, SqlContext.MaxUserLength, isNullable: true),
                new SqlColumn { Name = ChangedAt, DataKind = SqlDataKind.DateTimeOffset, IsNullable = false },
                Text(ChangedBy, SqlContext.MaxUserLength, isNullable: true),
                new SqlColumn { Name = RemovedAt, DataKind = SqlDataKind.DateTimeOffset },
                Text(RemovedBy, SqlContext.MaxUserLength, isNullable: true),
            ],
            KeyColumns = ValidationKey,
        },

        // What was done to a validation, an entry for each time: that it was added, changed,
        // or removed, by whom, when, and why, with the whole validation as it was from then
        // on. An entry is never changed, so what a validation was at any time can be read again.
        new SqlTable
        {
            Name = Changes,
            Columns =
            [
                Text(SubjectKind, 40),
                Text(SubjectId, DataValidationSubject.MaxIdLength),
                new SqlColumn { Name = Number, DataKind = SqlDataKind.Int32, IsNullable = false },
                new SqlColumn { Name = Sequence, DataKind = SqlDataKind.Int32, IsNullable = false },
                Text(Kind, 40),
                Text(Severity, 40),
                Text(Name, DataValidation.MaxNameLength),
                Text(Description, DataValidation.MaxDescriptionLength, isNullable: true),
                new SqlColumn { Name = Sql, DataKind = SqlDataKind.String, IsNullable = false },
                new SqlColumn { Name = Revision, DataKind = SqlDataKind.Int32, IsNullable = false },
                new SqlColumn { Name = ChangedAt, DataKind = SqlDataKind.DateTimeOffset, IsNullable = false },
                Text(ChangedBy, SqlContext.MaxUserLength, isNullable: true),
                Text(Comment, SqlContext.MaxCommentLength, isNullable: true),
            ],
            KeyColumns = [.. ValidationKey, Sequence],
            ForeignKeys = [ToValidation("fk_validation_change_validation")],
        },

        // At most one row for a validation: the check that holds now. There is none for a
        // validation that has not been checked since its SQL was changed, or since the data
        // it looks at was published.
        new SqlTable
        {
            Name = Results,
            Columns = CheckTableColumns,
            KeyColumns = ValidationKey,
            ForeignKeys = [ToValidation("fk_validation_result_validation")],
        },

        // Every check that was made. The execution it followed is recorded by its ID alone.
        new SqlTable
        {
            Name = Checks,
            Columns = CheckTableColumns,
            KeyColumns = [CheckId],
            Indexes =
            [
                // The checks of one validation, newest first.
                new SqlIndex
                {
                    Name = "ix_validation_check_validation",
                    KeyColumns =
                    [
                        new SqlSort(SubjectKind), new SqlSort(SubjectId), new SqlSort(Number), new SqlSort(CheckedAt),
                    ],
                },

                // The checks that followed one execution of a refresh run.
                new SqlIndex { Name = "ix_validation_check_execution", KeyColumns = [new SqlSort(ExecutionId)] },
            ],
            ForeignKeys = [ToValidation("fk_validation_check_validation")],
        },
    ];

    private static SqlColumn[] CheckTableColumns =>
    [
        new SqlColumn { Name = CheckId, DataKind = SqlDataKind.Uuid, IsNullable = false },
        Text(SubjectKind, 40),
        Text(SubjectId, DataValidationSubject.MaxIdLength),
        new SqlColumn { Name = Number, DataKind = SqlDataKind.Int32, IsNullable = false },
        new SqlColumn { Name = Revision, DataKind = SqlDataKind.Int32, IsNullable = false },
        Text(Severity, 40),
        Text(Outcome, 40),
        new SqlColumn { Name = FailingRows, DataKind = SqlDataKind.Int64 },
        new SqlColumn { Name = Reason, DataKind = SqlDataKind.String },
        new SqlColumn { Name = CheckedAt, DataKind = SqlDataKind.DateTimeOffset, IsNullable = false },
        Text(CheckedBy, SqlContext.MaxUserLength, isNullable: true),
        new SqlColumn { Name = ExecutionId, DataKind = SqlDataKind.Uuid },
        new SqlColumn { Name = DurationMs, DataKind = SqlDataKind.Int64, IsNullable = false },
    ];

    private static SqlColumn Text(SqlColumnName name, int maxLength, bool isNullable = false) =>
        new() { Name = name, DataKind = SqlDataKind.String, MaxLength = maxLength, IsNullable = isNullable };

    private static SqlForeignKey ToValidation(string name) => new()
    {
        Name = name,
        Columns = ValidationKey,
        ReferencedTable = Validations,
        ReferencedColumns = ValidationKey,
    };

    // Writing rows

    /// <summary>
    /// The command that shares the lock of refresh runs for the rest of the batch it is in:
    /// the first command of a batch that adds, changes, or removes a validation, or checks one
    /// on request. It fails, and the batch with it, while a run holds the lock.
    /// </summary>
    /// <remarks>
    /// A run checks the validations of each transformation as it publishes its rows. So a
    /// check that is asked for meanwhile would only be in its way, and a validation that
    /// changes under a run would be checked as something it no longer is.
    /// </remarks>
    public static ShareLockCommand ShareRefreshLock() => new(
        DataRefreshRegistry.Lock,
        "A refresh is running. No validation can be added, changed, removed, or checked on request until it has ended.");

    /// <summary>
    /// The commands that record a validation that is added: the validation, and that it was
    /// added, as the first entry of its changes.
    /// </summary>
    /// <param name="validation">The definition, with the number and the revision it is recorded as.</param>
    /// <param name="at">When it is added.</param>
    /// <param name="context">Who is adding it and why.</param>
    public static IEnumerable<ISqlCommand> Insert(DataValidation validation, DateTimeOffset at, SqlContext? context)
    {
        yield return new InsertRowsCommand(
            Validations,
            [
                SubjectKind, SubjectId, Number, Level, Severity, Name, Description, Sql, Revision, CreatedAt, CreatedBy,
                ChangedAt, ChangedBy, RemovedAt, RemovedBy,
            ],
            [[
                validation.Subject.Kind.ToString(),
                validation.Subject.Id,
                validation.Number,
                validation.Level.ToString(),
                validation.Severity.ToString(),
                validation.Name,
                validation.Description,
                validation.Sql,
                validation.Revision,
                at,
                context?.User,
                at,
                context?.User,
                null,
                null,
            ]]);
        yield return Record(DataValidationChange.Of(validation, 1, DataValidationChangeKind.Added, at, context));
    }

    /// <summary>
    /// The command that adds an entry to the record of a validation's changes. It fails when
    /// the validation has an entry of that sequence already, which is what keeps two changes
    /// that are made at the same moment from both being recorded as the next.
    /// </summary>
    public static InsertRowsCommand Record(DataValidationChange change) => new(
        Changes,
        ChangeColumns,
        [[
            change.Subject.Kind.ToString(),
            change.Subject.Id,
            change.Number,
            change.Sequence,
            change.Kind.ToString(),
            change.Severity.ToString(),
            change.Name,
            change.Description,
            change.Sql,
            change.Revision,
            change.ChangedAt,
            change.ChangedBy,
            change.Comment,
        ]]);

    /// <summary>
    /// The command that records a change to a validation: its name, description, severity,
    /// SQL, and revision. It fails when the validation is not there, or was removed.
    /// </summary>
    /// <param name="validation">The definition as it is to be, with the revision it is then at.</param>
    /// <param name="at">When it is changed.</param>
    /// <param name="context">Who is changing it.</param>
    public static UpdateRowsCommand Change(DataValidation validation, DateTimeOffset at, SqlContext? context) => new(
        Validations,
        [
            new SqlColumnValue(Severity, validation.Severity.ToString()),
            new SqlColumnValue(Name, validation.Name),
            new SqlColumnValue(Description, validation.Description),
            new SqlColumnValue(Sql, validation.Sql),
            new SqlColumnValue(Revision, validation.Revision),
            new SqlColumnValue(ChangedAt, at),
            new SqlColumnValue(ChangedBy, context?.User),
        ])
    {
        Filters = [.. ValidationIs(validation.Subject, validation.Number), .. NotRemoved],
        ExpectedRowCount = 1,
    };

    /// <summary>
    /// The command that records that a validation was removed. Its row stays. It fails when
    /// the validation is not there, or was removed already.
    /// </summary>
    public static UpdateRowsCommand Remove(DataValidationSubject subject, int number, DateTimeOffset at, SqlContext? context) => new(
        Validations, [new SqlColumnValue(RemovedAt, at), new SqlColumnValue(RemovedBy, context?.User)])
    {
        Filters = [.. ValidationIs(subject, number), .. NotRemoved],
        ExpectedRowCount = 1,
    };

    /// <summary>
    /// The commands that record a check that was made: among the checks, and as the one that
    /// holds now for its validation, in place of the one that did.
    /// </summary>
    public static IEnumerable<ISqlCommand> Record(DataValidationCheck check)
    {
        IReadOnlyList<object?> row =
        [
            check.Id,
            check.Subject.Kind.ToString(),
            check.Subject.Id,
            check.Number,
            check.Revision,
            check.Severity.ToString(),
            check.Outcome.ToString(),
            check.FailingRows,
            check.Reason,
            check.CheckedAt,
            check.CheckedBy,
            check.ExecutionId,
            check.DurationMs,
        ];
        yield return new InsertRowsCommand(Checks, CheckColumns, [row]);
        yield return new UpsertRowsCommand(Results, CheckColumns, [row]);
    }

    /// <summary>
    /// The command that removes the check that holds for one validation, for a validation whose
    /// SQL is changed or that is removed. It does nothing when there is none.
    /// </summary>
    public static DeleteRowsCommand DeleteResult(DataValidationSubject subject, int number) =>
        new(Results) { Filters = ValidationIs(subject, number) };

    /// <summary>
    /// The command that removes the checks that hold for the validations of one subject, for a
    /// subject whose data is published anew. The validations have then yet to be checked.
    /// </summary>
    public static DeleteRowsCommand DeleteResults(DataValidationSubject subject) =>
        new(Results) { Filters = OfSubject(subject) };

    /// <summary>
    /// The commands that remove everything that is recorded of the validations of one subject,
    /// for a subject that is removed: the checks and the changes first, then the validations
    /// themselves, with the ones that were removed before.
    /// </summary>
    public static IEnumerable<ISqlCommand> Delete(DataValidationSubject subject)
    {
        yield return new DeleteRowsCommand(Results) { Filters = OfSubject(subject) };
        yield return new DeleteRowsCommand(Checks) { Filters = OfSubject(subject) };
        yield return new DeleteRowsCommand(Changes) { Filters = OfSubject(subject) };
        yield return new DeleteRowsCommand(Validations) { Filters = OfSubject(subject) };
    }

    // Reading rows

    /// <summary>Checks that the database has the registry's tables, which setting it up creates.</summary>
    /// <exception cref="DatabaseNotSetUpException">One of the tables is missing.</exception>
    public static Task RequireAsync(ISqlDbController sql, SqlContext? context, CancellationToken cancellationToken) =>
        AbcDwDatabase.RequireTablesAsync(sql, Tables.Select(table => table.Name), context, cancellationToken);

    /// <summary>The filter that finds what is recorded of the validations of one subject.</summary>
    public static SqlFilter[] OfSubject(DataValidationSubject subject) =>
        [Is(SubjectKind, subject.Kind.ToString()), Is(SubjectId, subject.Id)];

    /// <summary>The filter that finds what is recorded of the validations of every subject of one kind.</summary>
    public static SqlFilter[] OfKind(DataValidationSubjectKind kind) => [Is(SubjectKind, kind.ToString())];

    /// <summary>The filter that finds what is recorded of one validation.</summary>
    public static SqlFilter[] ValidationIs(DataValidationSubject subject, int number) =>
        [.. OfSubject(subject), new SqlFilter(Number, SqlFilterOperator.Equal, number)];

    /// <summary>The filter that finds the checks that followed one execution of a refresh run.</summary>
    public static SqlFilter[] OfExecution(Guid executionId) => [new SqlFilter(ExecutionId, SqlFilterOperator.Equal, executionId)];

    /// <summary>The filter that leaves out the validations that were removed.</summary>
    public static SqlFilter[] NotRemoved { get; } = [new SqlFilter(RemovedAt, SqlFilterOperator.IsNull)];

    /// <summary>The filter that finds the validations whose SQL may name an environment variable.</summary>
    public static SqlFilter[] SqlMayNameAVariable { get; } = [new SqlFilter(Sql, SqlFilterOperator.Contains, "{env")];

    /// <summary>The order validations and their checks are read in: by number.</summary>
    public static SqlSort[] ByNumber { get; } = [new(Number)];

    /// <summary>The order the checks of a validation are listed in: the newest first.</summary>
    public static SqlSort[] NewestCheckFirst { get; } = [new(CheckedAt, Descending: true)];

    /// <summary>The order the changes of a validation are listed in: the latest first.</summary>
    public static SqlSort[] LatestChangeFirst { get; } = [new(Sequence, Descending: true)];

    /// <summary>The one column of the change table that tells which entries a validation has, without what they hold.</summary>
    public static SqlColumnName[] SequenceColumns { get; } = [Sequence];

    /// <summary>Which entry of its validation a row of the change table is.</summary>
    public static int SequenceOf(RegistryRow row) => (int)row[Sequence]!;

    /// <summary>
    /// The columns of the validation table that tell how a validation counts, without its
    /// name and its SQL: for reading the validations of many subjects at once.
    /// </summary>
    public static SqlColumnName[] CountedColumns { get; } = [SubjectKind, SubjectId, Number, Severity, Revision, RemovedAt];

    /// <summary>The subject of the validation a row of any of the tables is of.</summary>
    public static DataValidationSubject SubjectOf(RegistryRow row) => new(
        Enum.Parse<DataValidationSubjectKind>(row.Text(SubjectKind)), row.Text(SubjectId));

    /// <summary>The number of the validation a row of any of the tables is of.</summary>
    public static int NumberOf(RegistryRow row) => (int)row[Number]!;

    /// <summary>The revision a row of any of the tables is of.</summary>
    public static int RevisionOf(RegistryRow row) => (int)row[Revision]!;

    /// <summary>The severity a row of any of the tables records.</summary>
    public static DataValidationSeverity SeverityOf(RegistryRow row) => Enum.Parse<DataValidationSeverity>(row.Text(Severity));

    /// <summary>What a row of either table of checks says the check found.</summary>
    public static DataValidationOutcome OutcomeOf(RegistryRow row) => Enum.Parse<DataValidationOutcome>(row.Text(Outcome));

    /// <summary>Whether a row of the validation table is of a validation that was removed.</summary>
    public static bool IsRemoved(RegistryRow row) => row[RemovedAt] is not null;

    /// <summary>
    /// The validation a row of the validation table records, with the check that holds for it:
    /// the row of the result table that is of the same validation, when it is of the revision
    /// the validation is at.
    /// </summary>
    public static DataValidationState ToState(RegistryRow row, RegistryRow? result)
    {
        var revision = RevisionOf(row);
        return new DataValidationState(
            new DataValidation
            {
                Subject = SubjectOf(row),
                Number = NumberOf(row),
                Level = Enum.Parse<DataValidationLevel>(row.Text(Level)),
                Severity = SeverityOf(row),
                Name = row.Text(Name),
                Description = (string?)row[Description],
                Sql = row.Text(Sql),
                Revision = revision,
            },
            (DateTimeOffset)row[CreatedAt]!,
            (string?)row[CreatedBy],
            (DateTimeOffset)row[ChangedAt]!,
            (string?)row[ChangedBy],
            (DateTimeOffset?)row[RemovedAt],
            (string?)row[RemovedBy],
            result is not null && row[RemovedAt] is null && RevisionOf(result) == revision ? ToCheck(result) : null);
    }

    /// <summary>The entry a row of the change table records.</summary>
    public static DataValidationChange ToChange(RegistryRow row) => new(
        SubjectOf(row),
        NumberOf(row),
        SequenceOf(row),
        Enum.Parse<DataValidationChangeKind>(row.Text(Kind)),
        SeverityOf(row),
        row.Text(Name),
        (string?)row[Description],
        row.Text(Sql),
        RevisionOf(row),
        (DateTimeOffset)row[ChangedAt]!,
        (string?)row[ChangedBy],
        (string?)row[Comment]);

    /// <summary>The check a row of either table of checks records.</summary>
    public static DataValidationCheck ToCheck(RegistryRow row) => new(
        (Guid)row[CheckId]!,
        SubjectOf(row),
        NumberOf(row),
        RevisionOf(row),
        SeverityOf(row),
        OutcomeOf(row),
        (long?)row[FailingRows],
        (string?)row[Reason],
        (DateTimeOffset)row[CheckedAt]!,
        (string?)row[CheckedBy],
        (Guid?)row[ExecutionId],
        (long)row[DurationMs]!);

    private static SqlFilter Is(SqlColumnName column, string value) => new(column, SqlFilterOperator.Equal, value);
}
