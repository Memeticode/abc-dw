#nullable enable

namespace AbcDw;

/// <summary>
/// Creates, changes, drops, and reads references. Each reference is a table, its audit table,
/// and the triggers between them, managed as one.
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
/// </remarks>
public sealed class ReferenceDataController(ISqlDbController sql)
{
    private static readonly SqlTriggerEvents[] Changes =
        [SqlTriggerEvents.Insert, SqlTriggerEvents.Update, SqlTriggerEvents.Delete];

    // Creating, changing, dropping

    /// <summary>Creates the reference's table, audit table, and triggers.</summary>
    /// <exception cref="ArgumentException">The reference breaks a rule that <see cref="ReferenceData.Check"/> checks.</exception>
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

        var table = new SqlTable
        {
            Name = reference.Table,
            Columns = reference.Columns,
            KeyColumns = reference.KeyColumns,
        };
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
    /// Columns to rename, to give another kind or size, or to make allow null or stop allowing
    /// it, as <see cref="SqlColumnChange"/> describes. A key column can only be renamed or,
    /// when it holds text, given a larger max length.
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
    /// would cost before it is made.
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

        var commands = new List<ISqlCommand>
        {
            new AlterTableCommand(current.Table)
            {
                AddColumns = addColumns,
                DropColumns = dropColumns,
                ChangeColumns = changeColumns,
            },
        };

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

        return new BatchCommand(commands);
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

    /// <summary>
    /// Drops the reference's table and its audit table, with everything they hold. Does nothing
    /// when the reference does not exist. Fails while a foreign key of another table refers to it.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// A view, such as the input of a transformation, reads the reference's table or its audit table.
    /// </exception>
    public async Task DropAsync(string id, SqlContext? context = null, CancellationToken cancellationToken = default) =>
        await sql.ExecuteAsync(await PlanDropAsync(id, context, cancellationToken), context, cancellationToken);

    /// <summary>The commands that drop the reference.</summary>
    public async Task<BatchCommand> PlanDropAsync(
        string id, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        ReferenceData.CheckId(id);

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

        return new BatchCommand(
        [
            // Dropping the table drops its triggers.
            new DropObjectCommand(ReferenceData.TableOf(id), SqlObjectKind.Table),
            new DropObjectCommand(ReferenceData.AuditTableOf(id), SqlObjectKind.Table),
        ]);
    }

    // Reading

    /// <summary>Reads a reference as it is in the database, or null when it does not exist.</summary>
    public async Task<ReferenceData?> GetAsync(
        string id, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        ReferenceData.CheckId(id);
        var table = await sql.QueryAsync(new GetTableQuery(ReferenceData.TableOf(id)), context, cancellationToken);
        return table is null
            ? null
            : new ReferenceData { Id = id, Columns = table.Columns, KeyColumns = table.KeyColumns };
    }

    /// <summary>The IDs of the references in the database, in order.</summary>
    /// <exception cref="DatabaseNotSetUpException">
    /// The schema that holds the references does not exist. That is told apart from a database
    /// that has no references yet, because the first calls for setting the database up and
    /// the second for creating a reference.
    /// </exception>
    public async Task<IReadOnlyList<string>> ListAsync(
        SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        await AbcDwDatabase.RequireSchemaAsync(sql, ReferenceData.Schema, context, cancellationToken);
        var tables = await sql.QueryAsync(new GetTablesQuery(ReferenceData.Schema), context, cancellationToken);
        return tables
            .Where(table => !ReferenceData.IsAuditTable(table))
            .Select(table => table.Name)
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
