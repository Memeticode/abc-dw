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
    /// <exception cref="SqlBatchException">The database refused a step, for example because the table already exists.</exception>
    public Task CreateAsync(
        ReferenceData reference, SqlContext? context = null, CancellationToken cancellationToken = default) =>
        sql.ExecuteAsync(PlanCreate(reference), context, cancellationToken);

    /// <summary>The commands that create the reference.</summary>
    public BatchCommand PlanCreate(ReferenceData reference)
    {
        reference.Check();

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
            new CreateSchemaCommand(ReferenceData.Schema),
            new CreateTableCommand(table),
            new CreateTableCommand(audit),
            .. Triggers(reference),
        ]);
    }

    /// <summary>
    /// Adds columns to and drops columns from a reference and its audit table. A dropped
    /// column takes what the audit table recorded for it with it.
    /// </summary>
    /// <param name="id">The reference's ID.</param>
    /// <param name="addColumns">Columns to add, in order, after the existing ones. An added column always allows null.</param>
    /// <param name="dropColumns">Columns to drop. A key column cannot be dropped.</param>
    /// <param name="context">Who is making the change and why, or null when that is not known.</param>
    /// <param name="cancellationToken">Cancels the change.</param>
    /// <exception cref="InvalidOperationException">The reference does not exist.</exception>
    /// <exception cref="ArgumentException">
    /// A key column is dropped, or an added column has a name kept for the audit table, is
    /// already there, is an identity column, or breaks a rule of <see cref="SqlColumnRules"/>.
    /// </exception>
    /// <exception cref="SqlBatchException">The database refused a step.</exception>
    public async Task AlterAsync(
        string id,
        IReadOnlyList<SqlColumn> addColumns,
        IReadOnlyList<SqlColumnName> dropColumns,
        SqlContext? context = null,
        CancellationToken cancellationToken = default) =>
        await sql.ExecuteAsync(
            await PlanAlterAsync(id, addColumns, dropColumns, context, cancellationToken), context, cancellationToken);

    /// <summary>The commands that add columns to and drop columns from the reference as it is now.</summary>
    public async Task<BatchCommand> PlanAlterAsync(
        string id,
        IReadOnlyList<SqlColumn> addColumns,
        IReadOnlyList<SqlColumnName> dropColumns,
        SqlContext? context = null,
        CancellationToken cancellationToken = default)
    {
        var current = await GetAsync(id, context, cancellationToken)
            ?? throw new InvalidOperationException($"Reference '{id}' does not exist.");
        SqlColumnRules.CheckAdded(current.Table, addColumns);

        var dropped = dropColumns.ToHashSet();
        var changed = new ReferenceData
        {
            Id = id,
            Columns = [.. current.Columns.Where(column => !dropped.Contains(column.Name)), .. addColumns],
            KeyColumns = current.KeyColumns,
        };
        changed.Check();

        // The triggers name every column, so they are written again for the new set.
        return new BatchCommand(
        [
            new AlterTableCommand(current.Table) { AddColumns = addColumns, DropColumns = dropColumns },
            new AlterTableCommand(current.AuditTable)
            {
                AddColumns = addColumns.Select(AuditCopy).ToArray(),
                DropColumns = dropColumns,
            },
            .. Triggers(changed),
        ]);
    }

    /// <summary>
    /// Drops the reference's table and its audit table, with everything they hold. Does nothing
    /// when the reference does not exist. Fails while a foreign key of another table refers to it.
    /// </summary>
    public Task DropAsync(string id, SqlContext? context = null, CancellationToken cancellationToken = default) =>
        sql.ExecuteAsync(PlanDrop(id), context, cancellationToken);

    /// <summary>The commands that drop the reference.</summary>
    public BatchCommand PlanDrop(string id)
    {
        ReferenceData.CheckId(id);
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
    public async Task<IReadOnlyList<string>> ListAsync(
        SqlContext? context = null, CancellationToken cancellationToken = default)
    {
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
