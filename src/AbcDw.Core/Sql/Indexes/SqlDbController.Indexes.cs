namespace AbcDw;

// Adding indexes to an existing table, dropping them, and reading them.
public abstract partial class SqlDbController
{
    /// <summary>The statement that creates an index on a table.</summary>
    /// <remarks>
    /// The index must sort null as the smallest value, and a unique index must count null as a
    /// value, whatever the engine does by default.
    /// </remarks>
    protected abstract string CreateIndexSql(SqlObjectName table, SqlIndex index);

    /// <summary>The statement that drops an index of a table.</summary>
    protected abstract string DropIndexSql(SqlObjectName table, string index);

    /// <summary>
    /// The secondary indexes of a table in name order, leaving out the ones <see cref="SqlIndex"/>
    /// cannot describe. Empty when the table does not exist.
    /// </summary>
    protected abstract Task<List<SqlIndex>> GetIndexesAsync(SqlObjectName table, CancellationToken cancellationToken);

    /// <summary>Whether the table has an index of that name, of any kind.</summary>
    protected abstract Task<bool> IndexExistsAsync(
        SqlObjectName table, string index, CancellationToken cancellationToken);

    /// <summary>
    /// Whether a new index cannot take the name because an index of any table in the schema,
    /// or a table or view in the schema, already has it.
    /// </summary>
    /// <remarks>
    /// Some engines keep index names apart per table and others per schema. Checking the whole
    /// schema on every engine makes them refuse the same names.
    /// </remarks>
    protected abstract Task<bool> IndexNameIsTakenAsync(
        string schema, string index, CancellationToken cancellationToken);

    /// <summary>
    /// Whether an exception is the database refusing to build a unique index because rows of
    /// the table already repeat its key.
    /// </summary>
    protected abstract bool IsDuplicateInNewIndex(Exception exception);

    /// <summary>Checks that the names of a table's new indexes are free in its schema.</summary>
    private async Task CheckIndexNamesAsync(
        SqlObjectName table, IEnumerable<SqlIndex> indexes, CancellationToken cancellationToken)
    {
        foreach (var index in indexes)
        {
            if (index.Name == table.Name || await IndexNameIsTakenAsync(table.Schema, index.Name, cancellationToken))
            {
                throw new InvalidOperationException(
                    $"Cannot create index '{index.Name}' on {Label(table)} because schema '{table.Schema}' " +
                    "already has an index, table, or view of that name.");
            }
        }
    }

    /// <summary>An existing column that is about to become part of an index's key or of a foreign key.</summary>
    /// <param name="Name">The column's name.</param>
    /// <param name="MaxLength">
    /// The most characters the column is to hold when it is a text column with no max length
    /// yet: that of the column it will refer to, or <see cref="SqlColumnRules.MaxIndexedLength"/>.
    /// </param>
    protected sealed record SqlIndexableColumn(SqlColumnName Name, int MaxLength);

    /// <summary>
    /// The statements that make existing columns ready to be part of an index's key or of a
    /// foreign key, for an engine that needs such columns to have a bounded size. By default
    /// there are none, and a column with no max length keeps having none.
    /// </summary>
    protected virtual Task<List<string>> IndexableColumnStatementsAsync(
        SqlObjectName table, IReadOnlyList<SqlIndexableColumn> columns, CancellationToken cancellationToken) =>
        Task.FromResult(new List<string>());

    private async Task CreateIndexAsync(CreateIndexCommand command, CancellationToken cancellationToken)
    {
        var label = Label(command.Table);
        var table = await GetTableAsync(command.Table, cancellationToken)
            ?? throw new InvalidOperationException(
                $"Cannot create index '{command.Index.Name}' because table {label} does not exist.");
        await CheckIndexNamesAsync(command.Table, [command.Index], cancellationToken);
        var indexed = new SqlTable { Name = table.Name, Columns = table.Columns, Indexes = [command.Index] };
        SqlIndexRules.Check(indexed);
        SqlColumnRules.CheckIndexedSizes(indexed);

        var statements = await IndexableColumnStatementsAsync(
            command.Table,
            command.Index.KeyColumns
                .Select(key => new SqlIndexableColumn(key.Column, SqlColumnRules.MaxIndexedLength))
                .ToArray(),
            cancellationToken);
        statements.Add(CreateIndexSql(command.Table, command.Index));
        try
        {
            await RunInTransactionAsync(statements, cancellationToken);
        }
        catch (Exception duplicate) when (command.Index.IsUnique && IsDuplicateInNewIndex(duplicate))
        {
            // Said in the same words on every engine, and by the columns, as a refused row is.
            throw new InvalidOperationException(
                $"Cannot create a unique index on {label} ordered by {SqlCommandDescriptions.OrderedBy(command.Index)} " +
                "because some of its rows have the same " +
                $"{string.Join(", ", command.Index.KeyColumns.Select(key => key.Column.Name))} as another row.",
                duplicate);
        }
    }

    /// <summary>
    /// The statement that adds a unique constraint to a table, in which null counts as a value
    /// and which is judged when a statement ends.
    /// </summary>
    protected abstract string AddUniqueConstraintSql(SqlObjectName table, string name, IReadOnlyList<SqlColumnName> columns);

    private async Task CreateUniqueConstraintAsync(CreateUniqueConstraintCommand command, CancellationToken cancellationToken)
    {
        var label = Label(command.Table);
        var columns = string.Join(", ", command.Columns.Select(column => column.Name));
        var table = await GetTableAsync(command.Table, cancellationToken)
            ?? throw new InvalidOperationException($"Cannot keep {columns} unique in table {label} because it does not exist.");

        // The columns are held to what the key of an index is held to, which the constraint is kept by.
        var asIndex = new SqlIndex
        {
            Name = command.Name,
            KeyColumns = command.Columns.Select(column => new SqlSort(column)).ToArray(),
            IsUnique = true,
        };
        var indexed = new SqlTable { Name = table.Name, Columns = table.Columns, Indexes = [asIndex] };
        SqlIndexRules.Check(indexed);
        SqlColumnRules.CheckIndexedSizes(indexed);

        // Quoting the name checks that it is safe to write into the statement.
        var statement = AddUniqueConstraintSql(command.Table, command.Name, command.Columns);
        if (command.Name == command.Table.Name
            || await ConstraintNameIsTakenAsync(command.Table.Schema, command.Name, cancellationToken))
        {
            throw new InvalidOperationException(
                $"Cannot keep {columns} unique in table {label} because schema '{command.Table.Schema}' already has a " +
                "constraint, table, view, procedure, or function of the name the constraint was given.");
        }

        // A column that an engine needs to be of a bounded size is made so first, as for an index.
        var statements = await IndexableColumnStatementsAsync(
            command.Table,
            command.Columns.Select(column => new SqlIndexableColumn(column, SqlColumnRules.MaxIndexedLength)).ToArray(),
            cancellationToken);
        statements.Add(statement);
        try
        {
            await RunInTransactionAsync(statements, cancellationToken);
        }
        catch (Exception duplicate) when (IsDuplicateInNewIndex(duplicate))
        {
            // Said in the same words on every engine, and by the columns, as a refused row is.
            throw new InvalidOperationException(
                $"Cannot keep {columns} unique in table {label} because some of its rows have the same {columns} as " +
                "another row.",
                duplicate);
        }
    }

    private Task DropUniqueConstraintAsync(DropUniqueConstraintCommand command, CancellationToken cancellationToken) =>
        RunAsync($"ALTER TABLE {Quote(command.Table)} DROP CONSTRAINT IF EXISTS {Quote(command.Name)}", cancellationToken);

    private async Task DropIndexAsync(DropIndexCommand command, CancellationToken cancellationToken)
    {
        var statement = DropIndexSql(command.Table, command.Index);
        if (await IndexExistsAsync(command.Table, command.Index, cancellationToken))
        {
            await RunAsync(statement, cancellationToken);
        }
    }
}
