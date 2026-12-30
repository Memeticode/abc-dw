using System.Data.Common;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;

namespace AbcDw;

// Reading, adding, changing, and removing rows.
public abstract partial class SqlDbController
{
    // Reading

    /// <summary>What an engine needs to read one page of rows.</summary>
    /// <param name="Source">The table or view to read, or the function to call when <see cref="SqlRowsRead.IsFunction"/> says so.</param>
    /// <param name="Columns">The columns to return, in order.</param>
    /// <param name="Where">The WHERE clause with a leading space, or nothing when every row matches.</param>
    /// <param name="Orderings">The ORDER BY terms, most significant first. Empty when no order was asked for and the source has no key.</param>
    /// <param name="Values">The values the WHERE clause refers to as parameters.</param>
    /// <param name="Limit">The most rows to return.</param>
    /// <param name="Offset">How many matching rows to skip first.</param>
    protected sealed record SqlRowsRead(
        SqlObjectName Source,
        IReadOnlyList<SqlColumn> Columns,
        string Where,
        IReadOnlyList<string> Orderings,
        IReadOnlyList<SqlParameterValue> Values,
        int Limit,
        int Offset)
    {
        /// <summary>
        /// True when the source is a function that takes no parameters, which is read by
        /// calling it.
        /// </summary>
        public bool IsFunction { get; init; }

        /// <summary>The role the rows are read as, or null to read them as the login the controller connects with.</summary>
        public SqlRunAs? RunAs { get; init; }
    }

    /// <summary>
    /// The columns of a table or view as the system catalog describes them, in order. Empty
    /// when it does not exist.
    /// </summary>
    protected abstract Task<List<SqlCatalogColumn>> GetReadableColumnsAsync(
        SqlObjectName source, CancellationToken cancellationToken);

    /// <summary>
    /// Reads one page of rows and the total number of matching rows, both from the same
    /// snapshot of the data. Each value is null or the .NET type listed on <see cref="SqlRowSet"/>.
    /// </summary>
    protected abstract Task<SqlRowSet> ReadRowsAsync(SqlRowsRead read, CancellationToken cancellationToken);

    /// <summary>One ORDER BY or index key term for a column. Null must sort as the smallest value.</summary>
    protected abstract string SortSql(SqlSort sort);

    /// <summary>
    /// The condition that a text column matches a pattern, ignoring case. The pattern arrives
    /// as a parameter and uses <c>%</c> for any text and <c>\</c> as its escape character.
    /// </summary>
    /// <param name="column">The quoted column name.</param>
    /// <param name="parameter">The parameter's name, without a prefix.</param>
    protected abstract string TextMatchSql(string column, string parameter);

    /// <summary>Escapes the characters that have a special meaning in the engine's patterns.</summary>
    protected abstract string EscapeLike(string text);

    /// <summary>
    /// The expression that compares a text column exactly, character for character. By default
    /// the column itself, for an engine that already compares text that way.
    /// </summary>
    /// <param name="column">The quoted column name.</param>
    protected virtual string ExactTextSql(string column) => column;

    protected async Task<SqlRowSet> GetRowsAsync(GetRowsQuery query, CancellationToken cancellationToken)
    {
        var sourceLabel = Label(query.Source);
        var catalogColumns = await GetReadableColumnsAsync(query.Source, cancellationToken);
        if (catalogColumns.Count == 0)
        {
            throw new InvalidOperationException($"Cannot read rows because {sourceLabel} does not exist.");
        }

        // Only columns the query names have to map to a data kind, so a table with an
        // unsupported column can still be read by leaving that column out.
        var byName = catalogColumns.ToDictionary(column => column.Name, StringComparer.Ordinal);
        SqlColumn Resolve(SqlColumnName name) => byName.TryGetValue(name.Name ?? "", out var column)
            ? ToColumn(query.Source, column)
            : throw new ArgumentException($"{sourceLabel} has no column named '{name.Name}'.");

        var columns = query.Columns.Count > 0
            ? query.Columns.Select(Resolve).ToList()
            : catalogColumns.Select(column => ToColumn(query.Source, column)).ToList();

        var values = new List<SqlParameterValue>();
        var conditions = query.Filters.Select(filter => FilterSql(filter, Resolve(filter.Column), values)).ToList();
        var where = conditions.Count > 0 ? $" WHERE {string.Join(" AND ", conditions)}" : "";

        var orderings = new List<string>();
        var ordered = new HashSet<SqlColumnName>();
        foreach (var sort in query.Sorts)
        {
            SqlRowRules.CheckSort(Resolve(sort.Column));
            if (ordered.Add(sort.Column))
            {
                orderings.Add(SortSql(sort));
            }
        }

        // The key columns break ties, so paging through a table is stable.
        foreach (var key in await GetKeyColumnsAsync(query.Source, cancellationToken))
        {
            if (ordered.Add(key))
            {
                orderings.Add($"{Quote(key)} ASC");
            }
        }

        return await ReadRowsAsync(
            new SqlRowsRead(query.Source, columns, where, orderings, values, query.Limit, query.Offset)
            {
                RunAs = query.RunAs,
            },
            cancellationToken);
    }

    protected async Task<SqlRowSet> GetRowsByKeyAsync(GetRowsByKeyQuery query, CancellationToken cancellationToken)
    {
        var table = await GetRowTargetAsync(query.Table, "read rows by key", cancellationToken);
        var keys = SqlRowRules.CheckKeys(table, query.Keys);

        var byName = table.Columns.ToDictionary(column => column.Name);
        var columns = query.Columns.Count > 0
            ? query.Columns
                .Select(name => byName.TryGetValue(name, out var column)
                    ? column
                    : throw new ArgumentException($"{Label(query.Table)} has no column named '{name.Name}'."))
                .ToList()
            : table.Columns.ToList();
        var orderings = table.KeyColumns.Select(key => $"{Quote(key)} ASC").ToList();

        // A key finds one row at most, so the rows a statement finds are never more than its keys.
        var rows = new List<IReadOnlyList<object?>>();
        foreach (var (where, values, count) in KeyConditions(table, keys))
        {
            var found = await ReadRowsAsync(
                new SqlRowsRead(query.Table, columns, where, orderings, values, count, 0), cancellationToken);
            rows.AddRange(found.Rows);
        }

        return new SqlRowSet { Columns = columns, Rows = rows, TotalRowCount = rows.Count };
    }

    /// <summary>Builds the SQL for one filter and records its value as a parameter.</summary>
    private string FilterSql(SqlFilter filter, SqlColumn column, List<SqlParameterValue> values)
    {
        var name = Quote(column.Name);
        if (filter.Operator == SqlFilterOperator.IsNull)
        {
            return $"{name} IS NULL";
        }

        if (filter.Operator == SqlFilterOperator.IsNotNull)
        {
            return $"{name} IS NOT NULL";
        }

        var value = SqlRowRules.CheckFilter(filter, column)!;
        var parameter = $"p{values.Count}";

        switch (filter.Operator)
        {
            case SqlFilterOperator.Contains:
                values.Add(new SqlParameterValue(parameter, SqlDataKind.String, $"%{EscapeLike((string)value)}%"));
                return TextMatchSql(name, parameter);
            case SqlFilterOperator.StartsWith:
                values.Add(new SqlParameterValue(parameter, SqlDataKind.String, $"{EscapeLike((string)value)}%"));
                return TextMatchSql(name, parameter);
        }

        values.Add(new SqlParameterValue(parameter, column.DataKind, value));

        // Text equality is exact on every engine.
        var left = column.DataKind == SqlDataKind.String
            && filter.Operator is SqlFilterOperator.Equal or SqlFilterOperator.NotEqual
                ? ExactTextSql(name)
                : name;
        var comparison = filter.Operator switch
        {
            SqlFilterOperator.Equal => "=",
            // IS DISTINCT FROM also matches rows where the column is null.
            SqlFilterOperator.NotEqual => "IS DISTINCT FROM",
            SqlFilterOperator.LessThan => "<",
            SqlFilterOperator.LessThanOrEqual => "<=",
            SqlFilterOperator.GreaterThan => ">",
            _ => ">=",
        };
        return $"{left} {comparison} @{parameter}";
    }

    // Changing

    /// <summary>The most parameters the engine takes in one statement, with room to spare.</summary>
    protected abstract int MaxParametersPerStatement { get; }

    /// <summary>The most rows the engine takes in one list of values. By default there is no limit.</summary>
    protected virtual int MaxRowsPerStatement => int.MaxValue;

    /// <summary>
    /// The statement that adds rows to a table, or changes the rows whose key is already there.
    /// </summary>
    /// <param name="table">The table, with its columns and key.</param>
    /// <param name="columns">The columns that values are given for. They include every key column.</param>
    /// <param name="values">The rows as lists of parameters, in the form <c>(@p0, @p1), (@p2, @p3)</c>.</param>
    protected abstract string UpsertSql(SqlTable table, IReadOnlyList<SqlColumnName> columns, string values);

    /// <summary>
    /// Runs a statement that changes rows and returns how many rows it changed itself, not
    /// counting rows changed by the table's triggers.
    /// </summary>
    protected virtual async Task<long> ExecuteRowStatementAsync(DbCommand command, CancellationToken cancellationToken) =>
        await command.ExecuteNonQueryAsync(cancellationToken);

    /// <summary>One statement that changes rows, with the values it sends as parameters.</summary>
    private sealed record RowStatement(string Sql, List<SqlParameterValue> Values);

    private async Task InsertRowsAsync(InsertRowsCommand command, CancellationToken cancellationToken)
    {
        var table = await GetRowTargetAsync(command.Table, "add rows", cancellationToken);
        var rows = SqlRowRules.CheckInsert(table, command.Columns, command.Rows);

        var insertInto = $"INSERT INTO {Quote(command.Table)} ({string.Join(", ", command.Columns.Select(Quote))})";
        var statements = ValuesLists(table, command.Columns, rows)
            .Select(values => new RowStatement($"{insertInto} VALUES {values.Sql}", values.Values))
            .ToList();
        await ChangeRowsAsync(statements, null, RowChange.Add, command.Table, command.Columns, cancellationToken);
    }

    /// <summary>What an engine needs to add many rows to a table at once.</summary>
    /// <param name="Connection">The connection to add them on.</param>
    /// <param name="Transaction">The transaction to add them in.</param>
    /// <param name="Table">The table to add rows to.</param>
    /// <param name="Columns">The columns that values are given for, as the table has them.</param>
    /// <param name="Rows">
    /// The rows, each with one value for each column: null or the .NET type listed on
    /// <see cref="SqlRowSet"/> for the column's data kind. They are read once.
    /// </param>
    /// <param name="Seconds">How many seconds the database is given to take the rows.</param>
    protected sealed record SqlRowsWrite(
        DbConnection Connection,
        DbTransaction Transaction,
        SqlObjectName Table,
        IReadOnlyList<SqlColumn> Columns,
        IAsyncEnumerable<IReadOnlyList<object?>> Rows,
        int Seconds);

    /// <summary>
    /// Adds rows to a table by the way the engine has for taking many rows at once, reading
    /// them a row at a time. The table's triggers run and its rules are kept, as for rows that
    /// a statement adds, and a value that is null is stored as null. What it sent the database
    /// is listed with <see cref="Record"/>.
    /// </summary>
    protected abstract Task WriteRowsAsync(SqlRowsWrite write, CancellationToken cancellationToken);

    /// <summary>How many seconds a statement is given when nothing else was said.</summary>
    private const int UsualStatementSeconds = 30;

    private async Task BulkInsertRowsAsync(BulkInsertRowsCommand command, CancellationToken cancellationToken)
    {
        var table = await GetRowTargetAsync(command.Table, "add rows", cancellationToken);
        var columns = SqlRowRules.CheckInsertColumns(table, command.Columns);
        var rows = command.Rows ?? throw new ArgumentException($"No rows were given for {Label(command.Table)}.");

        // What reading a row fails with is kept, so that the command fails with exactly that,
        // however the engine's driver passes it on.
        Exception? unread = null;
        long read = 0;
        try
        {
            await ChangeRowsAsync(
                async (connection, transaction) =>
                {
                    var seconds = _session.Value?.StatementSeconds ?? UsualStatementSeconds;
                    await WriteRowsAsync(
                        new SqlRowsWrite(
                            connection, transaction, command.Table, columns, CheckedAsync(cancellationToken), seconds),
                        cancellationToken);
                    return read;
                },
                [],
                null,
                RowChange.Add,
                command.Table,
                command.Columns,
                cancellationToken);
        }
        catch (Exception) when (unread is not null)
        {
            ExceptionDispatchInfo.Capture(unread).Throw();
        }

        async IAsyncEnumerable<IReadOnlyList<object?>> CheckedAsync([EnumeratorCancellation] CancellationToken cancelled)
        {
            await using var source = rows.GetAsyncEnumerator(cancelled);
            while (true)
            {
                IReadOnlyList<object?> row;
                try
                {
                    if (!await source.MoveNextAsync())
                    {
                        break;
                    }

                    row = SqlRowRules.CheckBulkRow(table, columns, source.Current, ++read);
                }
                catch (Exception failure) when (failure is not OperationCanceledException)
                {
                    unread = failure;
                    throw;
                }

                yield return row;
            }
        }
    }

    private async Task UpsertRowsAsync(UpsertRowsCommand command, CancellationToken cancellationToken)
    {
        var table = await GetRowTargetAsync(command.Table, "add or change rows", cancellationToken);
        var rows = SqlRowRules.CheckUpsert(table, command.Columns, command.Rows);

        var statements = ValuesLists(table, command.Columns, rows)
            .Select(values => new RowStatement(UpsertSql(table, command.Columns, values.Sql), values.Values))
            .ToList();
        await ChangeRowsAsync(
            statements, null, RowChange.AddOrChange, command.Table, command.Columns, cancellationToken);
    }

    private async Task UpdateRowsAsync(UpdateRowsCommand command, CancellationToken cancellationToken)
    {
        SqlRowRules.CheckTarget(command.Filters, command.AllRows, command.ExpectedRowCount);
        var table = await GetRowTargetAsync(command.Table, "change rows", cancellationToken);
        var assignments = SqlRowRules.CheckUpdate(table, command.Values);

        var columns = table.Columns.ToDictionary(column => column.Name);
        var values = new List<SqlParameterValue>();
        var sets = new List<string>();
        foreach (var assignment in assignments)
        {
            var column = columns[assignment.Column];
            sets.Add($"{Quote(assignment.Column)} = {StoredValueSql(AddValue(values, column, assignment.Value), column)}");
        }

        var sql = $"UPDATE {Quote(command.Table)} SET {string.Join(", ", sets)}{Where(table, command.Filters, values)}";
        await ChangeRowsAsync(
            [new RowStatement(sql, values)],
            command.ExpectedRowCount,
            RowChange.Change,
            command.Table,
            assignments.Select(assignment => assignment.Column).ToArray(),
            cancellationToken);
    }

    private async Task DeleteRowsAsync(DeleteRowsCommand command, CancellationToken cancellationToken)
    {
        SqlRowRules.CheckTarget(command.Filters, command.AllRows, command.ExpectedRowCount);
        var table = await GetRowTargetAsync(command.Table, "remove rows", cancellationToken);

        var values = new List<SqlParameterValue>();
        var sql = $"DELETE FROM {Quote(command.Table)}{Where(table, command.Filters, values)}";
        await ChangeRowsAsync(
            [new RowStatement(sql, values)], command.ExpectedRowCount, RowChange.Remove, command.Table, [], cancellationToken);
    }

    private async Task DeleteRowsByKeyAsync(DeleteRowsByKeyCommand command, CancellationToken cancellationToken)
    {
        var table = await GetRowTargetAsync(command.Table, "remove rows", cancellationToken);
        var keys = SqlRowRules.CheckKeys(table, command.Keys);

        var statements = KeyConditions(table, keys)
            .Select(condition => new RowStatement($"DELETE FROM {Quote(command.Table)}{condition.Where}", condition.Values))
            .ToList();
        await ChangeRowsAsync(statements, null, RowChange.Remove, command.Table, [], cancellationToken);
    }

    /// <summary>What the list of keys in a statement is called there.</summary>
    private const string KeyList = "abcdw_keys";

    /// <summary>
    /// The WHERE clauses, each with a leading space, that a row of the table meets when its key
    /// is one of the keys: as many as the engine's limits split the keys over, each with the
    /// values it refers to as parameters and the number of keys it holds.
    /// </summary>
    /// <remarks>
    /// A statement is given its keys as a list of rows of their own, and the table's key
    /// columns are compared with it. The columns of that list are given names that no column
    /// of the table has, so that the name of a key column always means the table's.
    /// </remarks>
    private IEnumerable<(string Where, List<SqlParameterValue> Values, int Count)> KeyConditions(
        SqlTable table, IReadOnlyList<IReadOnlyList<object>> keys)
    {
        var byName = table.Columns.ToDictionary(column => column.Name);
        var keyColumns = table.KeyColumns.Select(key => byName[key]).ToList();

        var listColumn = "abcdw_key_";
        while (table.Columns.Any(column => (column.Name.Name ?? "").StartsWith(listColumn, StringComparison.OrdinalIgnoreCase)))
        {
            listColumn += "x";
        }

        var listColumns = keyColumns.Select((_, index) => Quote($"{listColumn}{index}")).ToList();
        var match = string.Join(
            " AND ", keyColumns.Select((column, index) => $"{Quote(column.Name)} = {KeyList}.{listColumns[index]}"));
        var keysPerStatement = Math.Clamp(MaxParametersPerStatement / keyColumns.Count, 1, MaxRowsPerStatement);

        foreach (var chunk in keys.Chunk(keysPerStatement))
        {
            var values = new List<SqlParameterValue>();
            var lists = chunk
                .Select(key => $"({string.Join(", ", key.Select((value, index) => $"@{AddValue(values, keyColumns[index], value)}"))})")
                .ToList();
            yield return (
                $" WHERE EXISTS (SELECT 1 FROM (VALUES {string.Join(", ", lists)}) AS {KeyList} " +
                $"({string.Join(", ", listColumns)}) WHERE {match})",
                values,
                chunk.Length);
        }
    }

    /// <summary>The table's columns and key, which is all that changing its rows needs to know.</summary>
    private async Task<SqlTable> GetRowTargetAsync(SqlObjectName name, string action, CancellationToken cancellationToken)
    {
        var columns = await GetTableColumnsAsync(name, cancellationToken);
        if (columns.Count == 0)
        {
            throw new InvalidOperationException($"Cannot {action} because table {Label(name)} does not exist.");
        }

        return new SqlTable
        {
            Name = name,
            Columns = columns,
            KeyColumns = await GetKeyColumnsAsync(name, cancellationToken),
        };
    }

    /// <summary>Records a value as a parameter and returns the parameter's name.</summary>
    private static string AddValue(List<SqlParameterValue> values, SqlColumn column, object? value)
    {
        var name = $"p{values.Count}";
        values.Add(new SqlParameterValue(name, column.DataKind, value ?? DBNull.Value));
        return name;
    }

    /// <summary>
    /// The expression that is the value a parameter carries for a column, in a statement that
    /// stores it. By default the parameter itself, with the engine's mark before its name. An
    /// engine that is sent a value in another form than the column keeps says here how the
    /// one is made of the other.
    /// </summary>
    /// <param name="parameter">The parameter's name, without a prefix.</param>
    /// <param name="column">The column the value is stored in.</param>
    protected virtual string StoredValueSql(string parameter, SqlColumn column) => $"@{parameter}";

    /// <summary>
    /// The value lists for the rows, as "(…), (…)", split over as many statements as the
    /// engine's parameter and row limits ask for.
    /// </summary>
    private IEnumerable<(string Sql, List<SqlParameterValue> Values)> ValuesLists(
        SqlTable table, IReadOnlyList<SqlColumnName> columnNames, IReadOnlyList<IReadOnlyList<object?>> rows)
    {
        var byName = table.Columns.ToDictionary(column => column.Name);
        var columns = columnNames.Select(name => byName[name]).ToList();
        var rowsPerStatement = Math.Clamp(MaxParametersPerStatement / columns.Count, 1, MaxRowsPerStatement);

        foreach (var chunk in rows.Chunk(rowsPerStatement))
        {
            var values = new List<SqlParameterValue>();
            var lists = chunk
                .Select(row => $"({string.Join(", ", row.Select((value, i) => StoredValueSql(AddValue(values, columns[i], value), columns[i])))})")
                .ToList();
            yield return (string.Join(", ", lists), values);
        }
    }

    /// <summary>The WHERE clause for the filters, or nothing when there are none.</summary>
    private string Where(SqlTable table, IReadOnlyList<SqlFilter> filters, List<SqlParameterValue> values)
    {
        var columns = table.Columns.ToDictionary(column => column.Name);
        var conditions = filters
            .Select(filter => columns.TryGetValue(filter.Column, out var column)
                ? FilterSql(filter, column, values)
                : throw new ArgumentException($"{Label(table.Name)} has no column named '{filter.Column.Name}'."))
            .ToList();
        return conditions.Count > 0 ? $" WHERE {string.Join(" AND ", conditions)}" : "";
    }

    private const string RowsSavepoint = "abcdw_rows";

    /// <summary>
    /// Runs the statements as one unit, and undoes them when they did not touch the expected
    /// number of rows or when the database refused them.
    /// </summary>
    /// <param name="statements">The statements to run.</param>
    /// <param name="expectedRowCount">How many rows the statements must change in all, or null for any number.</param>
    /// <param name="change">What the command does to the rows.</param>
    /// <param name="table">The table whose rows are changed.</param>
    /// <param name="written">The columns the statements give values to.</param>
    /// <param name="cancellationToken">Cancels the statements.</param>
    /// <exception cref="SqlConstraintException">
    /// The database refused the rows because they would break the table's key, a unique index,
    /// or a foreign key that the model can describe.
    /// </exception>
    private Task ChangeRowsAsync(
        IReadOnlyList<RowStatement> statements,
        int? expectedRowCount,
        RowChange change,
        SqlObjectName table,
        IReadOnlyCollection<SqlColumnName> written,
        CancellationToken cancellationToken)
    {
        return ChangeRowsAsync(
            RunAllAsync,
            statements.Select(statement => statement.Sql).ToArray(),
            expectedRowCount,
            change,
            table,
            written,
            cancellationToken);

        async Task<long> RunAllAsync(DbConnection onConnection, DbTransaction inTransaction)
        {
            long affected = 0;
            foreach (var statement in statements)
            {
                await using var command = CreateCommand(onConnection, inTransaction, statement.Sql);
                AddParameters(command, statement.Values);
                affected += await ExecuteRowStatementAsync(command, cancellationToken);
            }

            return affected;
        }
    }

    /// <summary>
    /// Changes rows as one unit, and undoes the change when it did not touch the expected
    /// number of rows or when the database refused it.
    /// </summary>
    /// <param name="run">Changes the rows on a connection and in a transaction, and returns how many it changed.</param>
    /// <param name="listed">The statements the change runs, as a batch lists them, when it is all statements.</param>
    /// <param name="expectedRowCount">How many rows must be changed in all, or null for any number.</param>
    /// <param name="change">What the command does to the rows.</param>
    /// <param name="table">The table whose rows are changed.</param>
    /// <param name="written">The columns that are given values.</param>
    /// <param name="cancellationToken">Cancels the change.</param>
    /// <exception cref="SqlConstraintException">
    /// The database refused the rows because they would break the table's key, a unique index,
    /// or a foreign key that the model can describe.
    /// </exception>
    private async Task ChangeRowsAsync(
        Func<DbConnection, DbTransaction, Task<long>> run,
        IReadOnlyList<string> listed,
        int? expectedRowCount,
        RowChange change,
        SqlObjectName table,
        IReadOnlyCollection<SqlColumnName> written,
        CancellationToken cancellationToken)
    {
        if (_session.Value is { } session)
        {
            // Inside a batch, failing here fails the batch, which undoes everything. The
            // savepoint keeps the transaction usable for long enough to find out which rule
            // of the table a refused change broke.
            session.Statements.AddRange(listed);
            await SaveAsync(session.Transaction, RowsSavepoint, cancellationToken);
            long changed;
            try
            {
                changed = await run(session.Connection, session.Transaction);
            }
            catch (Exception error) when (BrokenRuleOf(error) is { } broken)
            {
                SqlConstraintException? described = null;
                try
                {
                    await RollbackToAsync(session.Transaction, RowsSavepoint, cancellationToken);
                    described = await DescribeBrokenRuleAsync(broken, table, change, written, error, cancellationToken);
                }
                catch (Exception lookup) when (lookup is not OperationCanceledException)
                {
                    // The transaction cannot go on. What the database said is passed on as it is.
                }

                if (described is not null)
                {
                    throw described;
                }

                throw;
            }

            await ReleaseAsync(session.Transaction, RowsSavepoint, cancellationToken);
            CheckRowCount(changed, expectedRowCount, change, table);
            return;
        }

        await using var connection = await OpenChangeConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        long affected;
        try
        {
            affected = await run(connection, transaction);
        }
        catch (Exception error) when (BrokenRuleOf(error) is { } broken)
        {
            // Undone first, so that reading the table's rules does not wait for this change.
            await transaction.RollbackAsync(CancellationToken.None);
            if (await DescribeBrokenRuleAsync(broken, table, change, written, error, cancellationToken) is { } described)
            {
                throw described;
            }

            throw;
        }

        CheckRowCount(affected, expectedRowCount, change, table);
        await transaction.CommitAsync(cancellationToken);
    }

    private static void CheckRowCount(long affected, int? expected, RowChange change, SqlObjectName table)
    {
        if (expected is { } count && affected != count)
        {
            throw new InvalidOperationException(
                $"The command was meant to {Verb(change)} {count} row(s) of {Label(table)} " +
                $"but matched {affected}. Nothing was changed.");
        }
    }
}
