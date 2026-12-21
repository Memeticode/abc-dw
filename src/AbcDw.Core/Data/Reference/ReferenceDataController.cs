#nullable enable

namespace AbcDw;

/// <summary>
/// Creates, changes, drops, and reads references. Each reference is a table, its audit table,
/// and the triggers between them, managed as one. It also gives a reference's table indexes,
/// foreign keys to other references, and checks, and takes them away, and gives a reference
/// another description.
/// </summary>
/// <remarks>
/// <para>
/// Every change is one <see cref="BatchCommand"/>, so a reference is never left half made. The
/// <c>Plan</c> methods return that batch without running it, for use with
/// <see cref="PreviewBatchQuery"/> or as part of a larger batch.
/// </para>
/// <para>
/// The rows of a reference are changed with the ordinary row commands. The
/// <see cref="SqlContext"/> given with such a command is what the audit table records as who
/// made the change and why.
/// </para>
/// <para>
/// Each change to the definition of a reference, from its creation on, is recorded with who
/// made it, when, and why, as <see cref="GetDefinitionChangesAsync"/> reads it. The entry is
/// part of the change's batch, so a change is never made without it, nor recorded without
/// being made. Recording needs the tables of the reference registry, which setting the
/// database up creates: until then a reference cannot be created, changed, or dropped.
/// </para>
/// </remarks>
public sealed class ReferenceDataController(ISqlDbController sql)
{
    private static readonly SqlTriggerEvents[] Changes =
        [SqlTriggerEvents.Insert, SqlTriggerEvents.Update, SqlTriggerEvents.Delete];

    // Creating, changing, dropping

    /// <summary>
    /// Creates the reference's table, with its description as the table's comment, its audit
    /// table, and its triggers, and gives the table the foreign keys, checks, and indexes the
    /// reference lists, in that order and each kind in the order it is listed in.
    /// </summary>
    /// <remarks>
    /// <para>
    /// An index, a foreign key, or a check that the reference is created with is the same as
    /// one that is added to it afterwards, by <see cref="AddIndexAsync"/>,
    /// <see cref="AddForeignKeyAsync"/>, or <see cref="AddCheckAsync"/>: it is checked the same
    /// way, in the same words, and named the same way, the first of each kind with the number 1.
    /// It is all one batch, so a reference is not created without something it was to have.
    /// </para>
    /// <para>
    /// The record of the reference's definition gets one entry for all of it, that the
    /// reference was created, which lists what it was created with, as
    /// <see cref="ReferenceDataChange.Detail"/> describes.
    /// </para>
    /// </remarks>
    /// <exception cref="ArgumentException">
    /// The reference breaks a rule that <see cref="ReferenceData.Check"/> checks, or an index, a
    /// foreign key, or a check it lists breaks one that adding it to a reference checks.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// A reference that a foreign key is to refer to does not exist, or the reference lists
    /// the same index, foreign key, or check twice.
    /// </exception>
    /// <exception cref="DatabaseNotSetUpException">The schema that holds the references does not exist.</exception>
    /// <exception cref="SqlBatchException">The database refused a step, for example because the table already exists.</exception>
    public async Task CreateAsync(
        ReferenceData reference, SqlContext? context = null, CancellationToken cancellationToken = default) =>
        await sql.ExecuteAsync(await PlanCreateAsync(reference, context, cancellationToken), context, cancellationToken);

    /// <summary>The commands that create the reference.</summary>
    /// <remarks>
    /// The schema that holds the references is not created on the way. It comes into being
    /// when the database is set up, as <see cref="AbcDwDatabase"/> describes.
    /// </remarks>
    public async Task<BatchCommand> PlanCreateAsync(
        ReferenceData reference, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        reference.Check();
        await AbcDwDatabase.RequireSchemaAsync(sql, ReferenceData.Schema, context, cancellationToken);
        await ReferenceDataRegistry.RequireAsync(sql, context, cancellationToken);

        var table = new SqlTable
        {
            Name = reference.Table,
            Columns = reference.Columns,
            KeyColumns = reference.KeyColumns,
            Comment = reference.Description,
        };

        // The columns as the database is to hold them, which is what an index, a foreign key,
        // or a check is checked against, and what the entry of the creation keeps.
        var columns = SqlColumnRules.Sized(table, _ => null);

        // What the reference is given beyond its columns, one after another. Each is checked
        // against the reference as it stands with the ones before it, and named after them,
        // as it is when it is added to a reference that exists.
        var indexes = new List<SqlIndex>();
        var foreignKeys = new List<SqlForeignKey>();
        var checks = new List<ReferenceDataCheck>();
        ReferenceData Standing() => new()
        {
            Id = reference.Id,
            Columns = columns,
            KeyColumns = reference.KeyColumns,
            Description = reference.Description,
            Indexes = [.. indexes],
            ForeignKeys = [.. foreignKeys],
            Checks = [.. checks],
        };

        var given = new List<ISqlCommand>();
        var conditions = new List<ISqlCommand>();
        var createdWith = new List<string>();
        foreach (var asked in reference.ForeignKeys)
        {
            var foreignKey = await NewForeignKeyAsync(
                Standing(),
                asked.Columns,
                ReferenceData.ReferenceOf(asked.ReferencedTable) ?? "",
                asked.ReferencedColumns.Count == 0 ? null : asked.ReferencedColumns,
                context,
                cancellationToken);
            foreignKeys.Add(foreignKey);
            given.Add(new CreateForeignKeyCommand(reference.Table, foreignKey));
            createdWith.Add(ReferenceDataChange.CreatedWith("Foreign key", ReferenceDataChange.Describe(foreignKey)));
        }

        foreach (var condition in reference.Checks.Select(asked => asked.Condition!))
        {
            var (name, words) = NewCheck(Standing(), condition);
            checks.Add(new ReferenceDataCheck(new SqlCheck(name, [.. condition.Columns], ""), condition));
            given.Add(new CreateCheckCommand(reference.Table, name, condition));
            conditions.Add(ReferenceDataRegistry.RecordCheck(reference.Id, name, condition));
            createdWith.Add(ReferenceDataChange.CreatedWith("Check", words));
        }

        foreach (var asked in reference.Indexes)
        {
            var index = NewIndex(Standing(), asked.KeyColumns, asked.IsUnique);
            indexes.Add(index);
            given.Add(new CreateIndexCommand(reference.Table, index));
            createdWith.Add(ReferenceDataChange.CreatedWith("Index", ReferenceDataChange.Describe(index)));
        }

        // Entries that are there already are of a reference of the same ID that was dropped by
        // other means than AbcDw's. They are not this one's, which begins with being created.
        var leftover = await ReadSequencesAsync(reference.Id, context, cancellationToken);
        var created = new ReferenceDataChange(
            reference.Id,
            1,
            ReferenceDataChangeKind.Created,
            createdWith.Count == 0 ? null : string.Join('\n', createdWith),
            ReferenceDataChangeColumn.AllOf(Standing(), _ => null),
            reference.Description,
            DateTimeOffset.UtcNow,
            context?.User,
            context?.Comment);
        var audit = new SqlTable
        {
            Name = reference.AuditTable,
            Columns = [.. ReferenceDataAudit.Columns, .. reference.Columns.Select(AuditCopy)],
            KeyColumns = [ReferenceDataAudit.EventIdColumn],
            Indexes =
            [
                // Finds the changes to one row, oldest first.
                new SqlIndex
                {
                    Name = ReferenceData.AuditIndexOf(reference.Id),
                    KeyColumns =
                    [
                        .. reference.KeyColumns.Select(key => new SqlSort(key)),
                        new SqlSort(ReferenceDataAudit.EventIdColumn),
                    ],
                },
            ],
        };

        return new BatchCommand(
        [
            new CreateTableCommand(table),
            new CreateTableCommand(audit),
            .. Triggers(reference),
            .. given,
            .. leftover.Count > 0 ? ReferenceDataRegistry.Delete(reference.Id) : [],

            // After what is left over has gone, which the conditions of another reference's
            // checks of the same names would be part of.
            .. conditions,
            .. ReferenceDataRegistry.Record(created),
        ]);
    }

    /// <summary>
    /// Adds columns to a reference, drops columns from it, and changes columns it has, in its
    /// table and in its audit table alike. A dropped column takes what the audit table
    /// recorded for it with it.
    /// </summary>
    /// <param name="id">The reference's ID.</param>
    /// <param name="addColumns">Columns to add, in order, after the existing ones. An added column always allows null.</param>
    /// <param name="dropColumns">Columns to drop. A key column cannot be dropped.</param>
    /// <param name="changeColumns">
    /// Columns to rename, to give another kind or size, to make allow null or stop allowing
    /// it, or to give another comment, as <see cref="SqlColumnChange"/> describes. A key column
    /// can only be renamed, given another comment, or, when it holds text, given a larger max length.
    /// </param>
    /// <param name="loseHistory">
    /// What to do when the rows of the reference allow a change but its history does not,
    /// because a recorded change holds a value that the column could not hold afterwards. By
    /// default the change is refused. When true, each such value is cleared from the history:
    /// the recorded change stays, with no value for that column.
    /// </param>
    /// <param name="context">Who is making the change and why, or null when that is not known.</param>
    /// <param name="cancellationToken">Cancels the change.</param>
    /// <exception cref="InvalidOperationException">
    /// The reference does not exist, it has no column of a change's name, or the history would
    /// lose values and <paramref name="loseHistory"/> is false.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// A key column is dropped, or a column that is added or that a change results in has a
    /// name kept for the audit table, is already there, or breaks a rule of
    /// <see cref="SqlColumnRules"/>. An added column cannot be an identity column.
    /// </exception>
    /// <exception cref="SqlBatchException">
    /// The database refused a step. That includes a change that the rows of the reference do
    /// not allow: a column cannot stop allowing null while a row holds no value in it, nor
    /// take a kind or size that a value in a row does not fit.
    /// </exception>
    /// <remarks>
    /// The audit table's copy of a column always allows null, so making a column stop allowing
    /// null never costs any history. <see cref="GetHistoryLossAsync"/> tells what a change
    /// would cost before it is made. A change that leaves every column as it was is not recorded.
    /// </remarks>
    public async Task AlterAsync(
        string id,
        IReadOnlyList<SqlColumn> addColumns,
        IReadOnlyList<SqlColumnName> dropColumns,
        IReadOnlyList<SqlColumnChange> changeColumns,
        bool loseHistory = false,
        SqlContext? context = null,
        CancellationToken cancellationToken = default) =>
        await sql.ExecuteAsync(
            await PlanAlterAsync(id, addColumns, dropColumns, changeColumns, loseHistory, context, cancellationToken),
            context,
            cancellationToken);

    /// <summary>The commands that add, drop, and change columns of the reference as it is now.</summary>
    public async Task<BatchCommand> PlanAlterAsync(
        string id,
        IReadOnlyList<SqlColumn> addColumns,
        IReadOnlyList<SqlColumnName> dropColumns,
        IReadOnlyList<SqlColumnChange> changeColumns,
        bool loseHistory = false,
        SqlContext? context = null,
        CancellationToken cancellationToken = default)
    {
        var current = await GetAsync(id, context, cancellationToken)
            ?? throw new InvalidOperationException($"Reference '{id}' does not exist.");
        SqlColumnRules.CheckAdded(current.Table, addColumns);
        foreach (var added in addColumns)
        {
            ReferenceData.CheckKind(id, added);
        }

        var historyChanges = HistoryChanges(current, changeColumns);

        // A column keeps its place when it is changed. A change that is listed twice is for
        // the table to refuse.
        var dropped = dropColumns.ToHashSet();
        var changes = changeColumns
            .GroupBy(change => change.Column)
            .ToDictionary(group => group.Key, group => group.First().To);
        var changed = new ReferenceData
        {
            Id = id,
            Columns =
            [
                .. current.Columns
                    .Where(column => !dropped.Contains(column.Name))
                    .Select(column => changes.GetValueOrDefault(column.Name, column)),
                .. addColumns,
            ],
            KeyColumns = current.KeyColumns
                .Select(key => changes.TryGetValue(key, out var to) ? to.Name : key)
                .ToArray(),
        };
        changed.Check();
        var rebuilt = ChecksToRebuild(current, dropColumns, changeColumns);

        // Each column with the name it had before: none for one that is added, which can take
        // the name of one that is dropped.
        var addedNames = addColumns.Select(column => column.Name).ToHashSet();
        var renamedFrom = changeColumns
            .GroupBy(change => change.To.Name)
            .ToDictionary(group => group.Key, group => group.First().Column);
        var before = ReferenceDataChangeColumn.AllOf(current, name => name);
        var after = ReferenceDataChangeColumn.AllOf(
            changed,
            name => addedNames.Contains(name) ? null : renamedFrom.GetValueOrDefault(name, name),
            addedNames);
        var entries = addColumns.Count > 0 || dropColumns.Count > 0 || !ReferenceDataChange.SameColumns(before, after)
            ? await RecordAsync(
                current, ReferenceDataChangeKind.ColumnsChanged, null, after, current.Description, context, cancellationToken)
            : [];

        // What the history holds that the changed columns could not. It is cleared only when
        // the caller has said that history may be lost, and only where there is any to clear,
        // so the plan says that values are cleared exactly when they are.
        IReadOnlyList<SqlColumnChangeConflict> loss = historyChanges.Length > 0
            ? await sql.QueryAsync(
                new GetColumnChangeConflictsQuery(current.AuditTable, historyChanges), context, cancellationToken)
            : [];
        if (loss.Count > 0 && !loseHistory)
        {
            throw new InvalidOperationException(
                $"Changing reference '{id}' would lose history: {string.Join("; ", loss.Select(DescribeHistoryLoss))}. " +
                "Each such value would be cleared. Allow history to be lost to make the change anyway.");
        }

        var losing = loss.Select(lost => lost.Change.Column).ToHashSet();

        var commands = new List<ISqlCommand>();
        commands.AddRange(rebuilt.Select(check => new DropCheckCommand(current.Table, check.Name)));
        commands.Add(new AlterTableCommand(current.Table)
        {
            AddColumns = addColumns,
            DropColumns = dropColumns,
            ChangeColumns = changeColumns,
        });

        if (addColumns.Count > 0 || dropColumns.Count > 0 || historyChanges.Length > 0)
        {
            commands.Add(new AlterTableCommand(current.AuditTable)
            {
                AddColumns = addColumns.Select(AuditCopy).ToArray(),
                DropColumns = dropColumns,
                ChangeColumns = historyChanges
                    .Select(change => change with { ClearConflictingValues = losing.Contains(change.Column) })
                    .ToArray(),
            });
        }

        // The triggers name every column, so they are written again when the names change.
        if (addColumns.Count > 0 || dropColumns.Count > 0 || changeColumns.Any(change => change.To.Name != change.Column))
        {
            commands.AddRange(Triggers(changed));
        }

        foreach (var (name, condition) in rebuilt)
        {
            commands.Add(new CreateCheckCommand(current.Table, name, condition));
            commands.Add(ReferenceDataRegistry.DeleteCheck(id, name));
            commands.Add(ReferenceDataRegistry.RecordCheck(id, name, condition));
        }

        commands.AddRange(entries);
        return new BatchCommand(commands);
    }

    /// <summary>
    /// Checks a change of columns against the checks of a reference, and returns the checks
    /// that have to be written again because a column they read is renamed: each by its name,
    /// with its condition about the new names.
    /// </summary>
    /// <remarks>
    /// A check reads its columns as they are, so one that is to be dropped, or to change its
    /// kind or size, stays until the check is dropped. Not every engine renames a column that
    /// a check reads, so such a check is taken away before the column is renamed and given
    /// again after, under the same name. That can only be done for a check whose condition is
    /// known, which is one that was added through AbcDw.
    /// </remarks>
    /// <exception cref="InvalidOperationException">A change is one that a check of the reference stands in the way of.</exception>
    private static List<(string Name, SqlCheckCondition Condition)> ChecksToRebuild(
        ReferenceData reference, IReadOnlyList<SqlColumnName> dropColumns, IReadOnlyList<SqlColumnChange> changeColumns)
    {
        var rebuilt = new List<(string Name, SqlCheckCondition Condition)>();
        foreach (var check in reference.Checks)
        {
            var reads = check.Check.Columns;
            var label = $"because the check {(check.Condition is null ? "" : "that ")}{check.Describe(reference.Columns)} " +
                "reads it. Drop the check first.";
            foreach (var column in dropColumns.Where(reads.Contains))
            {
                throw new InvalidOperationException(
                    $"Column '{column.Name}' of reference '{reference.Id}' cannot be dropped {label}");
            }

            var renamed = new Dictionary<SqlColumnName, SqlColumnName>();
            foreach (var change in changeColumns.Where(change => reads.Contains(change.Column)))
            {
                var column = reference.Columns.First(candidate => candidate.Name == change.Column);
                if (SqlColumnChangeRules.ChangesKindOrSize(column, change.To))
                {
                    throw new InvalidOperationException(
                        $"Column '{change.Column.Name}' of reference '{reference.Id}' cannot change its kind or size {label}");
                }

                if (change.To.Name != change.Column)
                {
                    if (check.Condition is null)
                    {
                        // What it asks is not known in a form it could be written in again.
                        throw new InvalidOperationException(
                            $"Column '{change.Column.Name}' of reference '{reference.Id}' cannot be renamed {label}");
                    }

                    renamed[change.Column] = change.To.Name;
                }
            }

            if (renamed.Count > 0)
            {
                var condition = check.Condition!;
                rebuilt.Add((check.Check.Name, condition with
                {
                    Column = renamed.GetValueOrDefault(condition.Column, condition.Column),
                    OtherColumn = condition.OtherColumn is { } other ? renamed.GetValueOrDefault(other, other) : null,
                }));
            }
        }

        return rebuilt;
    }

    /// <summary>
    /// Tells what changing columns of a reference would cost its history: for each change that
    /// would cost any, how many recorded changes hold a value in the column that the column
    /// could not hold afterwards. Empty when no history would be lost. Nothing is changed.
    /// </summary>
    /// <param name="id">The reference's ID.</param>
    /// <param name="changeColumns">The changes, as they would be given to <see cref="AlterAsync"/>.</param>
    /// <param name="context">Who is asking and why, or null when that is not known.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <exception cref="InvalidOperationException">
    /// The reference does not exist, it has no column of a change's name, or a change asks for
    /// a kind the column cannot become.
    /// </exception>
    /// <remarks>
    /// Whether the rows of the reference themselves allow the changes is not part of the
    /// answer: <see cref="AlterAsync"/> refuses a change that they do not allow.
    /// </remarks>
    public async Task<IReadOnlyList<SqlColumnChangeConflict>> GetHistoryLossAsync(
        string id,
        IReadOnlyList<SqlColumnChange> changeColumns,
        SqlContext? context = null,
        CancellationToken cancellationToken = default)
    {
        var current = await GetAsync(id, context, cancellationToken)
            ?? throw new InvalidOperationException($"Reference '{id}' does not exist.");
        return await sql.QueryAsync(
            new GetColumnChangeConflictsQuery(current.AuditTable, HistoryChanges(current, changeColumns)),
            context,
            cancellationToken);
    }

    /// <summary>What a change would cost the history of a reference, in words.</summary>
    /// <param name="loss">One entry of what <see cref="GetHistoryLossAsync"/> returned.</param>
    public static string DescribeHistoryLoss(SqlColumnChangeConflict loss) =>
        $"{(loss.RowCount == 1 ? "1 recorded value" : $"{loss.RowCount} recorded values")} of " +
        $"'{loss.Change.Column.Name}' {(loss.RowCount == 1 ? "does" : "do")} not fit " +
        SqlColumnRules.KindAndSize(loss.Change.To);

    /// <summary>
    /// The changes that the audit table has to follow: those that give a column another name,
    /// kind, or size. Its copy of a column allows null whatever the reference's column does.
    /// </summary>
    private static SqlColumnChange[] HistoryChanges(ReferenceData reference, IReadOnlyList<SqlColumnChange> changeColumns)
    {
        var columns = reference.Columns.ToDictionary(column => column.Name);
        return changeColumns
            .Where(change =>
            {
                var column = columns.GetValueOrDefault(change.Column)
                    ?? throw new InvalidOperationException(
                        $"Reference '{reference.Id}' has no column named '{change.Column.Name}' to change.");

                // Checked here so that a kind the column cannot become is refused in the
                // name of the reference's own table, not of its audit table.
                SqlColumnChangeRules.CheckKind(reference.Table, column, change.To);
                return change.To.Name != change.Column || SqlColumnChangeRules.ChangesKindOrSize(column, change.To);
            })
            .Select(change => new SqlColumnChange(change.Column, AuditCopy(change.To)))
            .ToArray();
    }

    // Indexes

    /// <summary>
    /// Gives the reference's table an index: an ordered copy of some of its columns, which
    /// makes finding and sorting rows by them faster and, when it is unique, keeps two rows
    /// from holding the same values in them.
    /// </summary>
    /// <param name="id">The reference's ID.</param>
    /// <param name="columns">
    /// The columns the index is ordered by, most significant first, each from the smallest
    /// value to the largest or the other way round. At least one is needed.
    /// </param>
    /// <param name="isUnique">
    /// True when no two rows may hold the same values in the columns. Null counts as a value:
    /// two rows that both hold null in every one of them are the same there.
    /// </param>
    /// <param name="context">Who is making the change and why, or null when that is not known.</param>
    /// <param name="cancellationToken">Cancels the change.</param>
    /// <remarks>
    /// <para>
    /// The index is not given a name by the caller. It gets one made from the reference's ID
    /// and the next number that is free, as <see cref="ReferenceData.Indexes"/> describes,
    /// which <see cref="GetAsync"/> then reports with the index.
    /// </para>
    /// <para>
    /// The audit table gets no such index: it holds every value a row ever had, so nothing
    /// there is unique, and it is found by the key.
    /// </para>
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    /// The reference does not exist, or it already has an index ordered by the same columns
    /// in the same way.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// No column is given, or more than <see cref="SqlIndexRules.MaxColumns"/>, one is given
    /// twice or is not a column of the reference, or one holds JSON, binary values, text of
    /// any length, or text of more than <see cref="SqlColumnRules.MaxIndexedLength"/> characters.
    /// </exception>
    /// <exception cref="SqlBatchException">
    /// The database refused. That includes a unique index over columns in which rows of the
    /// reference already hold the same values.
    /// </exception>
    public async Task AddIndexAsync(
        string id,
        IReadOnlyList<SqlSort> columns,
        bool isUnique = false,
        SqlContext? context = null,
        CancellationToken cancellationToken = default) =>
        await sql.ExecuteAsync(
            await PlanAddIndexAsync(id, columns, isUnique, context, cancellationToken), context, cancellationToken);

    /// <summary>The command that gives the reference, as it is now, the index.</summary>
    public async Task<BatchCommand> PlanAddIndexAsync(
        string id,
        IReadOnlyList<SqlSort> columns,
        bool isUnique = false,
        SqlContext? context = null,
        CancellationToken cancellationToken = default)
    {
        var reference = await GetAsync(id, context, cancellationToken)
            ?? throw new InvalidOperationException($"Reference '{id}' does not exist.");
        var index = NewIndex(reference, columns, isUnique);

        return new BatchCommand(
        [
            new CreateIndexCommand(reference.Table, index),
            .. await RecordAsync(
                reference,
                ReferenceDataChangeKind.IndexAdded,
                ReferenceDataChange.Describe(index),
                ReferenceDataChangeColumn.AllOf(reference, name => name),
                reference.Description,
                context,
                cancellationToken),
        ]);
    }

    /// <summary>
    /// The index a reference is given, as the reference stands: checked against its columns
    /// and the indexes it has, and named with the next number after theirs. The reference need
    /// not be in the database yet.
    /// </summary>
    /// <exception cref="ArgumentException">A rule that <see cref="AddIndexAsync"/> lists is broken.</exception>
    /// <exception cref="InvalidOperationException">The reference already has an index ordered by the same columns in the same way.</exception>
    private static SqlIndex NewIndex(ReferenceData reference, IReadOnlyList<SqlSort> columns, bool isUnique)
    {
        var id = reference.Id;

        // Checked here, in the words of the reference: the index has a name that nobody who
        // asked for it has seen, so the table's own refusals, which name it, would say little.
        if (columns.Count == 0)
        {
            throw new ArgumentException($"An index of reference '{id}' needs at least one column to be ordered by.");
        }

        if (columns.Count > SqlIndexRules.MaxColumns)
        {
            throw new ArgumentException(
                $"An index of reference '{id}' can be ordered by at most {SqlIndexRules.MaxColumns} columns, " +
                $"not {columns.Count}.");
        }

        var known = reference.Columns.ToDictionary(column => column.Name);
        var given = new HashSet<SqlColumnName>();
        foreach (var sort in columns)
        {
            if (!known.TryGetValue(sort.Column, out var column))
            {
                throw new ArgumentException(
                    $"Reference '{id}' has no column named '{sort.Column.Name}' to order an index by.");
            }

            if (!given.Add(sort.Column))
            {
                throw new ArgumentException(
                    $"An index of reference '{id}' cannot be ordered by column '{sort.Column.Name}' more than once.");
            }

            if (WhyNotIndexed(column) is { } reason)
            {
                throw new ArgumentException(
                    $"An index of reference '{id}' cannot be ordered by column '{sort.Column.Name}': {reason}");
            }
        }

        var index = new SqlIndex
        {
            // The next number after the highest one in use, so a name is not given twice
            // while the index that has it is there.
            Name = ReferenceData.IndexNameOf(
                id,
                1 + reference.Indexes
                    .Select(existing => ReferenceData.IndexNumberOf(id, existing.Name) ?? 0)
                    .DefaultIfEmpty(0)
                    .Max()),
            KeyColumns = columns,
            IsUnique = isUnique,
        };

        // A second index in the same order would serve nothing the first does not. One that
        // is to differ only in being unique, or in no longer being, replaces the first.
        if (reference.Indexes.Any(existing => existing.KeyColumns.SequenceEqual(columns)))
        {
            throw new InvalidOperationException(
                $"Reference '{id}' already has an index ordered by {SqlCommandDescriptions.OrderedBy(index)}. " +
                "Drop that one first to have another in its place.");
        }

        return index;
    }

    /// <summary>
    /// Why a column of a reference cannot be one that an index is ordered by, in a sentence,
    /// or null when it can.
    /// </summary>
    /// <remarks>
    /// Not every engine can order by a value of any size, and the one that cannot would cut
    /// the column down to what it can. So a column has to say how much it holds before it is
    /// indexed, which leaves both engines with the same column and the audit table with the
    /// same copy of it.
    /// </remarks>
    public static string? WhyNotIndexed(SqlColumn column) => column switch
    {
        { DataKind: SqlDataKind.JSON } => "it holds JSON values, which have no order.",
        { DataKind: SqlDataKind.Binary } => "it holds binary values, which can be of any length.",
        { DataKind: SqlDataKind.Geography or SqlDataKind.Geometry } => "it holds shapes, which have no order.",
        { DataKind: SqlDataKind.String, MaxLength: null } =>
            "it holds text of any length. Give the column a max length of at most " +
            $"{SqlColumnRules.MaxIndexedLength} first.",
        { DataKind: SqlDataKind.String, MaxLength: > SqlColumnRules.MaxIndexedLength } =>
            $"it holds up to {column.MaxLength} characters, and a column an index is ordered by can hold at " +
            $"most {SqlColumnRules.MaxIndexedLength}.",
        _ => null,
    };

    /// <summary>
    /// Takes an index away from the reference's table. The rows and the columns are left as
    /// they are, and so is the key.
    /// </summary>
    /// <param name="id">The reference's ID.</param>
    /// <param name="index">The name of the index, as <see cref="GetAsync"/> reports it.</param>
    /// <param name="context">Who is making the change and why, or null when that is not known.</param>
    /// <param name="cancellationToken">Cancels the change.</param>
    /// <exception cref="InvalidOperationException">The reference does not exist, or has no index of that name.</exception>
    public async Task DropIndexAsync(
        string id, string index, SqlContext? context = null, CancellationToken cancellationToken = default) =>
        await sql.ExecuteAsync(await PlanDropIndexAsync(id, index, context, cancellationToken), context, cancellationToken);

    /// <summary>The command that takes the index away from the reference as it is now.</summary>
    public async Task<BatchCommand> PlanDropIndexAsync(
        string id, string index, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        var reference = await GetAsync(id, context, cancellationToken)
            ?? throw new InvalidOperationException($"Reference '{id}' does not exist.");
        var dropped = reference.Indexes.FirstOrDefault(existing => existing.Name == index)
            ?? throw new InvalidOperationException($"Reference '{id}' has no index named '{index}'.");

        return new BatchCommand(
        [
            new DropIndexCommand(reference.Table, index),
            .. await RecordAsync(
                reference,
                ReferenceDataChangeKind.IndexDropped,
                ReferenceDataChange.Describe(dropped),
                ReferenceDataChangeColumn.AllOf(reference, name => name),
                reference.Description,
                context,
                cancellationToken),
        ]);
    }

    // Foreign keys

    /// <summary>
    /// Gives the reference a foreign key to another reference: from then on, a row of this
    /// reference that holds values in the columns must match a row of the other one by its
    /// key, and a row of the other one cannot be removed, or given another key, while rows
    /// here refer to it.
    /// </summary>
    /// <param name="id">The reference's ID.</param>
    /// <param name="columns">
    /// The columns of this reference that refer to the other one: one for each column of the
    /// other one's key. A row that holds null in any of them refers to nothing.
    /// </param>
    /// <param name="referencedId">The ID of the reference referred to, which is another one than this.</param>
    /// <param name="referencedColumns">
    /// The key column of the other reference that each of <paramref name="columns"/> refers
    /// to, in the same order. They are the columns of its key, all of them, in any order. Left
    /// out, they are the columns of its key in key order.
    /// </param>
    /// <param name="context">Who is making the change and why, or null when that is not known.</param>
    /// <param name="cancellationToken">Cancels the change.</param>
    /// <remarks>
    /// <para>
    /// The foreign key is not given a name by the caller. It gets one made from the
    /// reference's ID and the next number that is free, as <see cref="ReferenceData.ForeignKeys"/>
    /// describes, which <see cref="GetAsync"/> then reports with it.
    /// </para>
    /// <para>
    /// A column has to hold what the key column it refers to holds, as
    /// <see cref="WhyNotReferring"/> tells. It is not made to: a column of another kind or
    /// size is refused, and so is the change, until the column has been given that kind and size.
    /// </para>
    /// <para>
    /// The audit table gets no such foreign key: it keeps what a row once held, also after
    /// the row that was referred to has gone.
    /// </para>
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    /// The reference or the one referred to does not exist, or the reference already has a
    /// foreign key from the same columns to the same reference.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// The reference is to refer to itself, the columns are not one for each column of the
    /// other reference's key, one is given twice or is not a column of the reference, the
    /// referenced columns are not the other reference's key, or a column does not hold what
    /// the key column it refers to holds.
    /// </exception>
    /// <exception cref="SqlBatchException">
    /// The database refused. That includes a foreign key that rows of the reference already
    /// break, because they refer to a row that the other reference does not have.
    /// </exception>
    public async Task AddForeignKeyAsync(
        string id,
        IReadOnlyList<SqlColumnName> columns,
        string referencedId,
        IReadOnlyList<SqlColumnName>? referencedColumns = null,
        SqlContext? context = null,
        CancellationToken cancellationToken = default) =>
        await sql.ExecuteAsync(
            await PlanAddForeignKeyAsync(id, columns, referencedId, referencedColumns, context, cancellationToken),
            context,
            cancellationToken);

    /// <summary>The command that gives the reference, as it is now, the foreign key.</summary>
    public async Task<BatchCommand> PlanAddForeignKeyAsync(
        string id,
        IReadOnlyList<SqlColumnName> columns,
        string referencedId,
        IReadOnlyList<SqlColumnName>? referencedColumns = null,
        SqlContext? context = null,
        CancellationToken cancellationToken = default)
    {
        var reference = await GetAsync(id, context, cancellationToken)
            ?? throw new InvalidOperationException($"Reference '{id}' does not exist.");
        var foreignKey = await NewForeignKeyAsync(
            reference, columns, referencedId, referencedColumns, context, cancellationToken);

        return new BatchCommand(
        [
            new CreateForeignKeyCommand(reference.Table, foreignKey),
            .. await RecordAsync(
                reference,
                ReferenceDataChangeKind.ForeignKeyAdded,
                ReferenceDataChange.Describe(foreignKey),
                ReferenceDataChangeColumn.AllOf(reference, name => name),
                reference.Description,
                context,
                cancellationToken),
        ]);
    }

    /// <summary>
    /// The foreign key a reference is given, as the reference stands: checked against its
    /// columns, the key of the reference it refers to, as that one is in the database, and
    /// the foreign keys it has, and named with the next number after theirs. The reference
    /// itself need not be in the database yet.
    /// </summary>
    /// <exception cref="ArgumentException">A rule that <see cref="AddForeignKeyAsync"/> lists is broken.</exception>
    /// <exception cref="InvalidOperationException">
    /// The reference referred to does not exist, or the reference already has a foreign key
    /// from the same columns to the same reference.
    /// </exception>
    private async Task<SqlForeignKey> NewForeignKeyAsync(
        ReferenceData reference,
        IReadOnlyList<SqlColumnName> columns,
        string referencedId,
        IReadOnlyList<SqlColumnName>? referencedColumns,
        SqlContext? context,
        CancellationToken cancellationToken)
    {
        var id = reference.Id;

        // Checked here, in the words of the references: the foreign key has a name that nobody
        // who asked for it has seen, so the table's own refusals, which name it, would say little.
        if (string.IsNullOrEmpty(referencedId))
        {
            throw new ArgumentException($"A foreign key of reference '{id}' needs a reference to refer to.");
        }

        if (referencedId == id)
        {
            throw new ArgumentException(
                $"Reference '{id}' cannot refer to itself. A foreign key refers to the key of another reference.");
        }

        var referenced = await GetAsync(referencedId, context, cancellationToken)
            ?? throw new InvalidOperationException(
                $"Reference '{referencedId}', which reference '{id}' is to refer to, does not exist.");
        var key = referenced.KeyColumns;
        var keyText = string.Join(", ", key.Select(column => column.Name));

        if (columns.Count != key.Count)
        {
            throw new ArgumentException(
                $"A foreign key to reference '{referencedId}' needs one column for each column of its key " +
                $"({keyText}), not {(columns.Count == 1 ? "1 column" : $"{columns.Count} columns")}.");
        }

        // The whole key and nothing else, each column of it once.
        var targets = referencedColumns ?? key;
        if (targets.Count != key.Count || targets.Distinct().Count() != key.Count || targets.Any(target => !key.Contains(target)))
        {
            throw new ArgumentException(
                $"A foreign key to reference '{referencedId}' refers to its key, which is {keyText}, and not to " +
                $"{(targets.Count == 0 ? "no columns" : string.Join(", ", targets.Select(column => column.Name)))}.");
        }

        var known = reference.Columns.ToDictionary(column => column.Name);
        var keyColumns = referenced.Columns.ToDictionary(column => column.Name);
        var given = new HashSet<SqlColumnName>();
        for (var i = 0; i < columns.Count; i++)
        {
            if (!known.TryGetValue(columns[i], out var column))
            {
                throw new ArgumentException(
                    $"Reference '{id}' has no column named '{columns[i].Name}' to refer to reference '{referencedId}' with.");
            }

            if (!given.Add(columns[i]))
            {
                throw new ArgumentException(
                    $"A foreign key of reference '{id}' cannot use column '{columns[i].Name}' more than once.");
            }

            if (WhyNotReferring(column, keyColumns[targets[i]]) is { } reason)
            {
                throw new ArgumentException(
                    $"Column '{columns[i].Name}' of reference '{id}' cannot refer to '{targets[i].Name}' of " +
                    $"reference '{referencedId}': {reason}");
            }
        }

        // Kept in the order of the key that is referred to, whatever order it was asked for
        // in, so that the same foreign key is always written, and told apart, the same way.
        var referring = targets
            .Select((target, i) => (Target: target, Column: columns[i]))
            .ToDictionary(pair => pair.Target, pair => pair.Column);
        var foreignKey = new SqlForeignKey
        {
            // The next number after the highest one in use, so a name is not given twice
            // while the foreign key that has it is there.
            Name = ReferenceData.ForeignKeyNameOf(
                id,
                1 + reference.ForeignKeys
                    .Select(existing => ReferenceData.ForeignKeyNumberOf(id, existing.Name) ?? 0)
                    .DefaultIfEmpty(0)
                    .Max()),
            Columns = key.Select(target => referring[target]).ToArray(),
            ReferencedTable = referenced.Table,
            ReferencedColumns = key,
        };

        // A second one between the same columns would keep nothing out that the first does not.
        if (reference.ForeignKeys.Any(existing =>
                existing.ReferencedTable == foreignKey.ReferencedTable
                && existing.Columns.Zip(existing.ReferencedColumns).ToHashSet()
                    .SetEquals(foreignKey.Columns.Zip(foreignKey.ReferencedColumns))))
        {
            throw new InvalidOperationException(
                $"Reference '{id}' already has a foreign key from " +
                $"{string.Join(", ", foreignKey.Columns.Select(column => column.Name))} to reference '{referencedId}'.");
        }

        return foreignKey;
    }

    /// <summary>
    /// Why a column of a reference cannot refer to a key column of another reference, in a
    /// sentence, or null when it can.
    /// </summary>
    /// <param name="column">The column that is to refer to the other.</param>
    /// <param name="keyColumn">The column of the other reference's key.</param>
    /// <param name="canBeResized">
    /// Whether the column can be given a max length, as a column of a reference can. A column
    /// of a transformation's table cannot: it holds what its SQL returns.
    /// </param>
    /// <remarks>
    /// The two hold the same kind of value, in the same size: text of the same max length, and
    /// decimal numbers of the same precision and scale. Not every engine needs the sizes to be
    /// the same, and the one that does would give a column that says no size the size it
    /// needs. So a column has to say how much it holds before it refers to another, which
    /// leaves both engines with the same column and the audit table with the same copy of it.
    /// Whether the column allows null does not matter.
    /// </remarks>
    public static string? WhyNotReferring(SqlColumn column, SqlColumn keyColumn, bool canBeResized = true)
    {
        var target = $"'{keyColumn.Name.Name}'";
        if (column.DataKind != keyColumn.DataKind)
        {
            return $"it holds {column.DataKind} values and {target} holds {keyColumn.DataKind} values. " +
                "Both must hold the same kind of value.";
        }

        switch (column.DataKind)
        {
            case SqlDataKind.JSON:
                return "it holds JSON values, which cannot be compared.";

            case SqlDataKind.Binary:
                return "it holds binary values, which can be of any length.";

            case SqlDataKind.Geography or SqlDataKind.Geometry:
                return "it holds shapes, which cannot be compared.";

            case SqlDataKind.String when column.MaxLength != keyColumn.MaxLength:
                return (column.MaxLength, keyColumn.MaxLength) switch
                {
                    (null, { } length) =>
                        $"it holds text of any length and {target} holds at most {length} characters. " +
                        (canBeResized
                            ? $"Give the column a max length of {length} first."
                            : "Both must hold text of the same length."),
                    ({ } length, null) =>
                        $"it holds at most {length} characters and {target} holds text of any length. " +
                        "Both must hold text of the same length.",
                    _ =>
                        $"it holds at most {column.MaxLength} characters and {target} holds at most " +
                        $"{keyColumn.MaxLength}. Both must hold text of the same length.",
                };

            case SqlDataKind.Decimal when Digits(column) != Digits(keyColumn):
                return $"it holds numbers with {DescribeDigits(column)}, and {target} holds numbers with " +
                    $"{DescribeDigits(keyColumn)}. Both must have the same precision and scale.";

            default:
                return null;
        }

        static (int Precision, int Scale) Digits(SqlColumn column) =>
            (column.Precision ?? SqlColumnRules.DefaultPrecision, column.Scale ?? SqlColumnRules.DefaultScale);

        static string DescribeDigits(SqlColumn column) =>
            $"{Digits(column).Precision} digits, {Digits(column).Scale} of them after the decimal point";
    }

    /// <summary>
    /// Takes a foreign key away from the reference's table. The rows and the columns are left
    /// as they are, on both sides. Rows can then refer to rows that are not there.
    /// </summary>
    /// <param name="id">The reference's ID.</param>
    /// <param name="foreignKey">The name of the foreign key, as <see cref="GetAsync"/> reports it.</param>
    /// <param name="context">Who is making the change and why, or null when that is not known.</param>
    /// <param name="cancellationToken">Cancels the change.</param>
    /// <exception cref="InvalidOperationException">The reference does not exist, or has no foreign key of that name.</exception>
    public async Task DropForeignKeyAsync(
        string id, string foreignKey, SqlContext? context = null, CancellationToken cancellationToken = default) =>
        await sql.ExecuteAsync(
            await PlanDropForeignKeyAsync(id, foreignKey, context, cancellationToken), context, cancellationToken);

    /// <summary>The command that takes the foreign key away from the reference as it is now.</summary>
    public async Task<BatchCommand> PlanDropForeignKeyAsync(
        string id, string foreignKey, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        var reference = await GetAsync(id, context, cancellationToken)
            ?? throw new InvalidOperationException($"Reference '{id}' does not exist.");
        var dropped = reference.ForeignKeys.FirstOrDefault(existing => existing.Name == foreignKey)
            ?? throw new InvalidOperationException($"Reference '{id}' has no foreign key named '{foreignKey}'.");

        return new BatchCommand(
        [
            new DropForeignKeyCommand(reference.Table, foreignKey),
            .. await RecordAsync(
                reference,
                ReferenceDataChangeKind.ForeignKeyDropped,
                ReferenceDataChange.Describe(dropped),
                ReferenceDataChangeColumn.AllOf(reference, name => name),
                reference.Description,
                context,
                cancellationToken),
        ]);
    }

    // Checks

    /// <summary>
    /// Gives the reference's table a check: from then on, every row of the reference meets the
    /// condition, or holds null in a column the condition reads.
    /// </summary>
    /// <param name="id">The reference's ID.</param>
    /// <param name="condition">What the check asks of the rows, as <see cref="SqlCheckCondition"/> describes it.</param>
    /// <param name="context">Who is making the change and why, or null when that is not known.</param>
    /// <param name="cancellationToken">Cancels the change.</param>
    /// <remarks>
    /// <para>
    /// The check is not given a name by the caller. It gets one made from the reference's ID
    /// and the next number that is free, as <see cref="ReferenceData.Checks"/> describes, which
    /// <see cref="GetAsync"/> then reports with it. The condition is recorded in the reference
    /// registry, so that the check can be told in words, and written again when a column it
    /// reads is renamed.
    /// </para>
    /// <para>
    /// The audit table gets no such check: it keeps what the rows held before the check was there.
    /// </para>
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    /// The reference does not exist, or it already has a check that asks the same.
    /// </exception>
    /// <exception cref="ArgumentException">The condition breaks a rule of <see cref="SqlCheckRules"/> for the reference's columns.</exception>
    /// <exception cref="SqlBatchException">
    /// The database refused. That includes a check that rows of the reference do not meet,
    /// which says how many and gives the keys of the first few.
    /// </exception>
    public async Task AddCheckAsync(
        string id, SqlCheckCondition condition, SqlContext? context = null, CancellationToken cancellationToken = default) =>
        await sql.ExecuteAsync(await PlanAddCheckAsync(id, condition, context, cancellationToken), context, cancellationToken);

    /// <summary>The commands that give the reference, as it is now, the check.</summary>
    public async Task<BatchCommand> PlanAddCheckAsync(
        string id, SqlCheckCondition condition, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(condition);
        var reference = await GetAsync(id, context, cancellationToken)
            ?? throw new InvalidOperationException($"Reference '{id}' does not exist.");
        var (name, words) = NewCheck(reference, condition);
        return new BatchCommand(
        [
            new CreateCheckCommand(reference.Table, name, condition),
            ReferenceDataRegistry.RecordCheck(id, name, condition),
            .. await RecordAsync(
                reference,
                ReferenceDataChangeKind.CheckAdded,
                words,
                ReferenceDataChangeColumn.AllOf(reference, column => column),
                reference.Description,
                context,
                cancellationToken),
        ]);
    }

    /// <summary>
    /// The check a reference is given, as the reference stands: its condition checked against
    /// the reference's columns and the checks it has, the name it gets, with the next number
    /// after theirs, and what it asks in words. The reference need not be in the database yet.
    /// </summary>
    /// <exception cref="ArgumentException">The condition breaks a rule of <see cref="SqlCheckRules"/> for the reference's columns.</exception>
    /// <exception cref="InvalidOperationException">The reference already has a check that asks the same.</exception>
    private static (string Name, string Words) NewCheck(ReferenceData reference, SqlCheckCondition condition)
    {
        var id = reference.Id;
        SqlCheckRules.Check(reference.Table, reference.Columns, condition);
        var words = SqlCheckRules.Describe(
            condition, reference.Columns.First(column => column.Name == condition.Column).DataKind);

        // A second one that asks the same would keep nothing out that the first does not.
        if (reference.Checks.Any(existing => existing.Condition?.SameAs(condition) == true))
        {
            throw new InvalidOperationException($"Reference '{id}' already has the check that {words}.");
        }

        // The next number after the highest one in use, so a name is not given twice while the
        // check that has it is there.
        var name = ReferenceData.CheckNameOf(
            id,
            1 + reference.Checks
                .Select(existing => ReferenceData.CheckNumberOf(id, existing.Check.Name) ?? 0)
                .DefaultIfEmpty(0)
                .Max());
        return (name, words);
    }

    /// <summary>
    /// Takes a check away from the reference's table. The rows and the columns are left as
    /// they are. Rows can then hold what the check kept out.
    /// </summary>
    /// <param name="id">The reference's ID.</param>
    /// <param name="check">The name of the check, as <see cref="GetAsync"/> reports it.</param>
    /// <param name="context">Who is making the change and why, or null when that is not known.</param>
    /// <param name="cancellationToken">Cancels the change.</param>
    /// <exception cref="InvalidOperationException">The reference does not exist, or has no check of that name.</exception>
    public async Task DropCheckAsync(
        string id, string check, SqlContext? context = null, CancellationToken cancellationToken = default) =>
        await sql.ExecuteAsync(await PlanDropCheckAsync(id, check, context, cancellationToken), context, cancellationToken);

    /// <summary>The commands that take the check away from the reference as it is now.</summary>
    public async Task<BatchCommand> PlanDropCheckAsync(
        string id, string check, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        var reference = await GetAsync(id, context, cancellationToken)
            ?? throw new InvalidOperationException($"Reference '{id}' does not exist.");
        var dropped = reference.Checks.FirstOrDefault(existing => existing.Check.Name == check)
            ?? throw new InvalidOperationException($"Reference '{id}' has no check named '{check}'.");

        return new BatchCommand(
        [
            new DropCheckCommand(reference.Table, check),
            ReferenceDataRegistry.DeleteCheck(id, check),
            .. await RecordAsync(
                reference,
                ReferenceDataChangeKind.CheckDropped,
                dropped.Describe(reference.Columns),
                ReferenceDataChangeColumn.AllOf(reference, name => name),
                reference.Description,
                context,
                cancellationToken),
        ]);
    }

    // The description

    /// <summary>
    /// Gives the reference another description, in place of the one it has, or takes its
    /// description away. The description is the comment of the reference's table, and the
    /// change is an entry of the record of its definition, which keeps the description it has
    /// from then on. Giving it the description it has already does nothing, and is no entry.
    /// </summary>
    /// <param name="id">The reference's ID.</param>
    /// <param name="description">
    /// The description, in plain text, or null to take it away. Text that is empty or only
    /// spaces counts as none.
    /// </param>
    /// <param name="context">Who is making the change and why, or null when that is not known.</param>
    /// <param name="cancellationToken">Cancels the change.</param>
    /// <exception cref="InvalidOperationException">The reference does not exist.</exception>
    /// <exception cref="ArgumentException">
    /// The ID is not valid, or the description breaks a rule of <see cref="DescriptionRules"/>.
    /// </exception>
    /// <exception cref="SqlBatchException">
    /// The database refused a step, for example because another change was recorded since the
    /// reference was read.
    /// </exception>
    public async Task SetDescriptionAsync(
        string id, string? description, SqlContext? context = null, CancellationToken cancellationToken = default) =>
        await sql.ExecuteAsync(
            await PlanSetDescriptionAsync(id, description, context, cancellationToken), context, cancellationToken);

    /// <summary>The commands that give the reference as it is now the description, or none when it has it already.</summary>
    public async Task<BatchCommand> PlanSetDescriptionAsync(
        string id, string? description, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        ReferenceData.CheckId(id);
        description = string.IsNullOrWhiteSpace(description) ? null : description;
        DescriptionRules.Check($"reference '{id}'", description);
        var reference = await GetAsync(id, context, cancellationToken)
            ?? throw new InvalidOperationException($"Reference '{id}' does not exist.");
        if (reference.Description == description)
        {
            return new BatchCommand([]);
        }

        return new BatchCommand(
        [
            new SetTableCommentCommand(reference.Table, description),
            .. await RecordAsync(
                reference,
                ReferenceDataChangeKind.DescriptionChanged,
                null,
                ReferenceDataChangeColumn.AllOf(reference, name => name),
                description,
                context,
                cancellationToken),
        ]);
    }

    // Dropping

    /// <summary>
    /// Drops the reference's table and its audit table, with everything they hold, its own
    /// foreign keys and checks included, and the record of its definition. Does nothing when the
    /// reference does not exist.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// A view, such as the input of a transformation, reads the reference's table or its audit
    /// table, or a foreign key of another table, such as that of another reference, refers to
    /// the reference's table.
    /// </exception>
    public async Task DropAsync(string id, SqlContext? context = null, CancellationToken cancellationToken = default) =>
        await sql.ExecuteAsync(await PlanDropAsync(id, context, cancellationToken), context, cancellationToken);

    /// <summary>The commands that drop the reference.</summary>
    public async Task<BatchCommand> PlanDropAsync(
        string id, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        ReferenceData.CheckId(id);
        await ReferenceDataRegistry.RequireAsync(sql, context, cancellationToken);

        // Not every engine stops a table from being dropped while a view reads it.
        var readers = new List<SqlObjectName>();
        foreach (var table in new[] { ReferenceData.TableOf(id), ReferenceData.AuditTableOf(id) })
        {
            readers.AddRange(await sql.QueryAsync(new GetReadingViewsQuery(table), context, cancellationToken));
        }

        if (readers.Count > 0)
        {
            var views = readers.Distinct().Select(view => $"{view.Schema}.{view.Name}").ToList();
            throw new InvalidOperationException(
                $"Reference '{id}' cannot be dropped because {(views.Count == 1 ? "view" : "views")} " +
                $"{string.Join(", ", views)} {(views.Count == 1 ? "reads" : "read")} it.");
        }

        // Said here by who refers to it and through what. The database would refuse too, and
        // name a foreign key that nobody has seen. A foreign key of its own goes with it.
        var others = (await sql.QueryAsync(
                new GetReferencingForeignKeysQuery(ReferenceData.TableOf(id)), context, cancellationToken))
            .Where(other => other.Table != ReferenceData.TableOf(id))
            .ToList();

        // The table of a transformation is told by the transformation, when one is registered under its name.
        var transformations = others.Any(other => other.Table.Schema == DataTransformationInternalDefinition.OutputSchema)
            ? (await new DataTransformationController(sql).ListAsync(context, cancellationToken))
                .Select(transformation => transformation.Id)
                .ToHashSet(StringComparer.Ordinal)
            : [];
        var referring = others
            .Select(other =>
                (ReferenceData.ReferenceOf(other.Table) is { } reference
                    ? $"reference '{reference}'"
                    : other.Table.Schema == DataTransformationInternalDefinition.OutputSchema
                      && transformations.Contains(other.Table.Name)
                        ? $"transformation '{other.Table.Name}'"
                        : $"table {other.Table.Schema}.{other.Table.Name}") +
                $" (through {string.Join(", ", other.ForeignKey.Columns.Select(column => column.Name))})")
            .ToList();
        if (referring.Count > 0)
        {
            throw new InvalidOperationException(
                $"Reference '{id}' cannot be dropped because {string.Join(" and ", referring)} " +
                $"{(referring.Count == 1 ? "refers" : "refer")} to it. " +
                $"Drop {(referring.Count == 1 ? "that foreign key" : "those foreign keys")} first.");
        }

        return new BatchCommand(
        [
            // Dropping the table drops its triggers.
            new DropObjectCommand(ReferenceData.TableOf(id), SqlObjectKind.Table),
            new DropObjectCommand(ReferenceData.AuditTableOf(id), SqlObjectKind.Table),
            .. ReferenceDataRegistry.Delete(id),
        ]);
    }

    // Reading

    /// <summary>
    /// Reads a reference as it is in the database, with its description, its columns, its key,
    /// its indexes, its foreign keys, and its checks, or null when it does not exist.
    /// </summary>
    public async Task<ReferenceData?> GetAsync(
        string id, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        ReferenceData.CheckId(id);
        var table = await sql.QueryAsync(new GetTableQuery(ReferenceData.TableOf(id)), context, cancellationToken);
        if (table is null)
        {
            return null;
        }

        // A condition is the check's while the check reads the columns it is about. One that
        // was dropped by other means, and made again over other columns, is not.
        var conditions = table.Checks.Count > 0
            ? await ReadConditionsAsync(id, context, cancellationToken)
            : new Dictionary<string, SqlCheckCondition>();
        return new ReferenceData
        {
            Id = id,
            Columns = table.Columns,
            KeyColumns = table.KeyColumns,
            Description = table.Comment,

            // The ones the reference was given come in the order they were given in, which
            // is the order of their numbers and not of their names: 10 is after 9.
            Indexes = table.Indexes
                .OrderBy(index => ReferenceData.IndexNumberOf(id, index.Name) ?? int.MaxValue)
                .ThenBy(index => index.Name, StringComparer.Ordinal)
                .ToArray(),
            ForeignKeys = table.ForeignKeys
                .OrderBy(foreignKey => ReferenceData.ForeignKeyNumberOf(id, foreignKey.Name) ?? int.MaxValue)
                .ThenBy(foreignKey => foreignKey.Name, StringComparer.Ordinal)
                .ToArray(),
            Checks = table.Checks
                .Select(check => new ReferenceDataCheck(
                    check,
                    conditions.GetValueOrDefault(check.Name) is { } condition
                    && condition.Columns.All(check.Columns.Contains)
                        ? condition
                        : null))
                .OrderBy(check => ReferenceData.CheckNumberOf(id, check.Check.Name) ?? int.MaxValue)
                .ThenBy(check => check.Check.Name, StringComparer.Ordinal)
                .ToArray(),
        };
    }

    /// <summary>The conditions the checks of a reference were given, by the name of each check.</summary>
    private async Task<Dictionary<string, SqlCheckCondition>> ReadConditionsAsync(
        string id, SqlContext? context, CancellationToken cancellationToken)
    {
        try
        {
            // Only the table it reads: one that a later version of the registry added is not
            // needed to read the conditions.
            await AbcDwDatabase.RequireTablesAsync(sql, [ReferenceDataRegistry.Checks], context, cancellationToken);
        }
        catch (DatabaseNotSetUpException)
        {
            // A database that was set up before checks were kept has no conditions to read.
            // Its checks were made by other means, and are told by their SQL.
            return new Dictionary<string, SqlCheckCondition>();
        }

        var rows = await RegistryRow.ReadAllAsync(
            sql, ReferenceDataRegistry.Checks, ReferenceDataRegistry.OfReference(id), [], context, cancellationToken);
        return rows.ToDictionary(
            ReferenceDataRegistry.CheckNameOf, ReferenceDataRegistry.ToCondition, StringComparer.Ordinal);
    }

    /// <summary>
    /// Reads what was done to the definition of a reference, the latest first: an entry for
    /// its creation, and for each time columns were added, dropped, or changed, an index, a
    /// foreign key, or a check was added or dropped, or the reference was described otherwise.
    /// Empty when there is no such reference.
    /// </summary>
    /// <remarks>
    /// A reference that was created before its definition was kept, and has not been changed
    /// since, has one entry that is not recorded: what it is now, as
    /// <see cref="ReferenceDataChange.Unrecorded"/> describes. Its first change records that
    /// entry before its own.
    /// </remarks>
    /// <exception cref="DatabaseNotSetUpException">The tables of the reference registry are missing.</exception>
    public async Task<IReadOnlyList<ReferenceDataChange>> GetDefinitionChangesAsync(
        string id, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        ReferenceData.CheckId(id);
        await ReferenceDataRegistry.RequireAsync(sql, context, cancellationToken);
        var rows = await RegistryRow.ReadAllAsync(
            sql,
            ReferenceDataRegistry.Changes,
            ReferenceDataRegistry.OfReference(id),
            ReferenceDataRegistry.LatestChangeFirst,
            context,
            cancellationToken);
        if (rows.Count == 0)
        {
            return await GetAsync(id, context, cancellationToken) is { } reference
                ? [ReferenceDataChange.Unrecorded(reference)]
                : [];
        }

        var columns = (await RegistryRow.ReadAllAsync(
                sql,
                ReferenceDataRegistry.ChangeColumns,
                ReferenceDataRegistry.OfReference(id),
                ReferenceDataRegistry.ColumnOrder,
                context,
                cancellationToken))
            .ToLookup(ReferenceDataRegistry.SequenceOf);
        var descriptions = (await RegistryRow.ReadAllAsync(
                sql,
                ReferenceDataRegistry.ChangeDescriptions,
                ReferenceDataRegistry.OfReference(id),
                [],
                context,
                cancellationToken))
            .ToDictionary(ReferenceDataRegistry.SequenceOf, ReferenceDataRegistry.DescriptionOf);
        return rows
            .Select(row =>
            {
                var sequence = ReferenceDataRegistry.SequenceOf(row);
                return ReferenceDataRegistry.ToChange(row, columns[sequence], descriptions.GetValueOrDefault(sequence));
            })
            .ToArray();
    }

    /// <summary>
    /// The commands that record a change to a reference as the next entry of its definition,
    /// with the columns and the description it has afterwards. A reference that has no entries
    /// yet, because it was created before they were kept, first gets the one that says what it
    /// was until then.
    /// </summary>
    /// <param name="current">The reference as it is before the change.</param>
    /// <param name="kind">What the change is.</param>
    /// <param name="detail">Which index, foreign key, or check it adds or drops, in words, or null.</param>
    /// <param name="columns">The columns the reference has afterwards.</param>
    /// <param name="description">The description the reference has afterwards, or null for none.</param>
    /// <param name="context">Who makes the change and why.</param>
    /// <param name="cancellationToken">Cancels the read of the entries there are.</param>
    private async Task<IReadOnlyList<ISqlCommand>> RecordAsync(
        ReferenceData current,
        ReferenceDataChangeKind kind,
        string? detail,
        IReadOnlyList<ReferenceDataChangeColumn> columns,
        string? description,
        SqlContext? context,
        CancellationToken cancellationToken)
    {
        await ReferenceDataRegistry.RequireAsync(sql, context, cancellationToken);
        var recorded = await ReadSequencesAsync(current.Id, context, cancellationToken);
        var commands = new List<ISqlCommand>();
        var last = recorded.Count == 0 ? 0 : recorded.Max();
        if (last == 0)
        {
            var existing = ReferenceDataChange.Unrecorded(current);
            commands.AddRange(ReferenceDataRegistry.Record(existing));
            last = existing.Sequence;
        }

        commands.AddRange(ReferenceDataRegistry.Record(new ReferenceDataChange(
            current.Id, last + 1, kind, detail, columns, description, DateTimeOffset.UtcNow, context?.User, context?.Comment)));
        return commands;
    }

    /// <summary>Which entries of its definition a reference has, by sequence, without what they hold.</summary>
    private async Task<IReadOnlyList<int>> ReadSequencesAsync(string id, SqlContext? context, CancellationToken cancellationToken)
    {
        var rows = await RegistryRow.ReadAllAsync(
            sql,
            ReferenceDataRegistry.Changes,
            ReferenceDataRegistry.SequenceColumns,
            ReferenceDataRegistry.OfReference(id),
            [],
            context,
            cancellationToken);
        return rows.Select(ReferenceDataRegistry.SequenceOf).ToArray();
    }

    /// <summary>The references in the database, each with its description, in the order of their IDs.</summary>
    /// <exception cref="DatabaseNotSetUpException">
    /// The schema that holds the references does not exist. That is told apart from a database
    /// that has no references yet, because the first calls for setting the database up and
    /// the second for creating a reference.
    /// </exception>
    public async Task<IReadOnlyList<ReferenceDataSummary>> ListAsync(
        SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        await AbcDwDatabase.RequireSchemaAsync(sql, ReferenceData.Schema, context, cancellationToken);
        var tables = await sql.QueryAsync(new GetTablesQuery(ReferenceData.Schema), context, cancellationToken);
        var descriptions = await sql.QueryAsync(new GetTableCommentsQuery(ReferenceData.Schema), context, cancellationToken);
        return tables
            .Where(table => !ReferenceData.IsAuditTable(table))
            .Select(table => new ReferenceDataSummary(table.Name, descriptions.GetValueOrDefault(table.Name)))
            .ToArray();
    }

    /// <summary>
    /// Reads the changes that were made to one row of a reference, as rows of its audit table:
    /// the columns of <see cref="ReferenceDataAudit"/>, then the reference's own.
    /// </summary>
    /// <param name="id">The reference's ID.</param>
    /// <param name="key">A value for each key column of the reference.</param>
    /// <param name="limit">The most changes to return, from 1 to <see cref="GetRowsQuery.MaxLimit"/>.</param>
    /// <param name="offset">How many changes to skip before the first one returned.</param>
    /// <param name="newestFirst">True to read the latest change first. By default the oldest comes first.</param>
    /// <param name="context">Who is reading and why, or null when that is not known.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <exception cref="InvalidOperationException">The reference does not exist.</exception>
    /// <exception cref="ArgumentException">The key does not give exactly one value for each key column.</exception>
    public async Task<SqlRowSet> GetRowHistoryAsync(
        string id,
        IReadOnlyList<SqlColumnValue> key,
        int limit = GetRowsQuery.MaxLimit,
        int offset = 0,
        bool newestFirst = false,
        SqlContext? context = null,
        CancellationToken cancellationToken = default)
    {
        var reference = await GetAsync(id, context, cancellationToken)
            ?? throw new InvalidOperationException($"Reference '{id}' does not exist.");

        var given = key.Select(value => value.Column).ToList();
        if (given.Count != reference.KeyColumns.Count || reference.KeyColumns.Any(column => !given.Contains(column)))
        {
            throw new ArgumentException(
                $"The history of a row of reference '{id}' needs one value for each key column: " +
                $"{string.Join(", ", reference.KeyColumns.Select(column => column.Name))}.");
        }

        return await sql.QueryAsync(
            new GetRowsQuery(reference.AuditTable, limit, offset)
            {
                Filters = key
                    .Select(value => new SqlFilter(value.Column, SqlFilterOperator.Equal, value.Value))
                    .ToArray(),
                Sorts = [new SqlSort(ReferenceDataAudit.EventIdColumn, newestFirst)],
            },
            context,
            cancellationToken);
    }

    /// <summary>
    /// Reads the changes that were made to the rows of a reference, as rows of its audit table:
    /// the columns of <see cref="ReferenceDataAudit"/>, then the reference's own.
    /// </summary>
    /// <param name="id">The reference's ID.</param>
    /// <param name="limit">The most changes to return, from 1 to <see cref="GetRowsQuery.MaxLimit"/>.</param>
    /// <param name="offset">How many changes to skip before the first one returned.</param>
    /// <param name="newestFirst">True to read the latest change first. By default the oldest comes first.</param>
    /// <param name="context">Who is reading and why, or null when that is not known.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <exception cref="InvalidOperationException">The reference does not exist.</exception>
    public async Task<SqlRowSet> GetChangesAsync(
        string id,
        int limit = GetRowsQuery.MaxLimit,
        int offset = 0,
        bool newestFirst = false,
        SqlContext? context = null,
        CancellationToken cancellationToken = default)
    {
        var reference = await GetAsync(id, context, cancellationToken)
            ?? throw new InvalidOperationException($"Reference '{id}' does not exist.");

        return await sql.QueryAsync(
            new GetRowsQuery(reference.AuditTable, limit, offset)
            {
                Sorts = [new SqlSort(ReferenceDataAudit.EventIdColumn, newestFirst)],
            },
            context,
            cancellationToken);
    }

    // The audit triggers

    /// <summary>
    /// The audit table's copy of a reference column: the same kind and size, never an
    /// identity column, and always allowing null.
    /// </summary>
    private static SqlColumn AuditCopy(SqlColumn column) => new()
    {
        Name = column.Name,
        DataKind = column.DataKind,
        MaxLength = column.MaxLength,
        Precision = column.Precision,
        Scale = column.Scale,
    };

    /// <summary>The commands that create the reference's audit triggers, or replace them.</summary>
    /// <remarks>
    /// There is one trigger for each kind of change, because on some engines a trigger can
    /// read the new rows, the old rows, or both, depending on the kind of change it runs after.
    /// Apart from what the dialect supplies, the statements are the same on every engine.
    /// </remarks>
    private IEnumerable<ISqlCommand> Triggers(ReferenceData reference)
    {
        var dialect = sql.Dialect;
        var audit = dialect.Quote(reference.AuditTable);
        var columns = reference.Columns.Select(column => dialect.Quote(column.Name)).ToList();

        // Whether a row of one set has the same key as a row of another.
        string SameKey(string left, string right) => string.Join(
            " AND ", reference.KeyColumns.Select(key => $"{left}.{dialect.Quote(key)} = {right}.{dialect.Quote(key)}"));

        // Adds one audit row for each row of a set of changed rows.
        string Record(string change, string rows, string where = "") =>
            $"INSERT INTO {audit} ({dialect.Quote(ReferenceDataAudit.EventColumn)}, " +
            $"{dialect.Quote(ReferenceDataAudit.EventAtColumn)}, {dialect.Quote(ReferenceDataAudit.EventByColumn)}, " +
            $"{dialect.Quote(ReferenceDataAudit.EventCommentColumn)}, {string.Join(", ", columns)})\n" +
            $"SELECT {change}, {dialect.CurrentTimestamp}, {dialect.ContextUser}, {dialect.ContextComment}, " +
            $"{string.Join(", ", columns.Select(column => $"{rows}.{column}"))}\n" +
            $"FROM {(rows == "i" ? "inserted" : "deleted")} AS {rows}{where};";

        // A key the audit table has seen before was removed at some point, or it could not be added now.
        var added =
            $"CASE WHEN EXISTS (SELECT 1 FROM {audit} AS a WHERE {SameKey("a", "i")}) " +
            $"THEN '{ReferenceDataAudit.Undeleted}' ELSE '{ReferenceDataAudit.Created}' END";

        // An update can change a row's key. The old key is then recorded as removed and the
        // new one as added, so the last change recorded for a key always tells whether it is there.
        var updated =
            $"CASE WHEN EXISTS (SELECT 1 FROM deleted AS d WHERE {SameKey("d", "i")}) " +
            $"THEN '{ReferenceDataAudit.Updated}' " +
            $"WHEN EXISTS (SELECT 1 FROM {audit} AS a WHERE {SameKey("a", "i")}) " +
            $"THEN '{ReferenceDataAudit.Undeleted}' ELSE '{ReferenceDataAudit.Created}' END";
        var keyIsGone = $"\nWHERE NOT EXISTS (SELECT 1 FROM inserted AS i WHERE {SameKey("i", "d")})";

        foreach (var change in Changes)
        {
            var definition = change switch
            {
                SqlTriggerEvents.Insert => Record(added, "i"),
                SqlTriggerEvents.Delete => Record($"'{ReferenceDataAudit.Deleted}'", "d"),
                _ => Record($"'{ReferenceDataAudit.Deleted}'", "d", keyIsGone) + "\n" + Record(updated, "i"),
            };

            yield return new CreateOrReplaceTriggerCommand(new SqlTrigger
            {
                Name = ReferenceData.AuditTriggerOf(reference.Id, change),
                Table = reference.Table,
                Events = change,
                Definition = definition,
            });
        }
    }
}
