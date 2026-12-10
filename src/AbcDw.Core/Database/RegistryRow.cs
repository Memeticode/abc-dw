namespace AbcDw;

/// <summary>
/// One row of a table of AbcDw's own, read by column name, and reading every row of such a
/// table that meets some filters.
/// </summary>
internal sealed class RegistryRow(IReadOnlyList<SqlColumn> columns, IReadOnlyList<object?> values)
{
    public object? this[SqlColumnName column]
    {
        get
        {
            for (var i = 0; i < columns.Count; i++)
            {
                if (columns[i].Name == column)
                {
                    return values[i];
                }
            }

            throw new InvalidOperationException($"The registry has no column named '{column.Name}'.");
        }
    }

    public string Text(SqlColumnName column) => (string)this[column]!;

    /// <summary>
    /// Reads every row of a registry table that meets the filters. A query returns one page,
    /// so the pages are read one after another until there are no more.
    /// </summary>
    public static Task<List<RegistryRow>> ReadAllAsync(
        ISqlDbController sql,
        SqlObjectName table,
        IReadOnlyList<SqlFilter> filters,
        IReadOnlyList<SqlSort> sorts,
        SqlContext? context,
        CancellationToken cancellationToken) =>
        ReadAllAsync(sql, table, [], filters, sorts, context, cancellationToken);

    /// <summary>
    /// Reads some columns of every row of a registry table that meets the filters, for a table
    /// with a column that is long and not needed, such as the SQL of a definition.
    /// </summary>
    /// <param name="columns">The columns to read. Empty reads every column.</param>
    public static async Task<List<RegistryRow>> ReadAllAsync(
        ISqlDbController sql,
        SqlObjectName table,
        IReadOnlyList<SqlColumnName> columns,
        IReadOnlyList<SqlFilter> filters,
        IReadOnlyList<SqlSort> sorts,
        SqlContext? context,
        CancellationToken cancellationToken)
    {
        var rows = new List<RegistryRow>();
        while (true)
        {
            var page = await sql.QueryAsync(
                new GetRowsQuery(table, GetRowsQuery.MaxLimit, rows.Count) { Columns = columns, Filters = filters, Sorts = sorts },
                context,
                cancellationToken);
            rows.AddRange(page.Rows.Select(values => new RegistryRow(page.Columns, values)));
            if (page.Rows.Count == 0 || rows.Count >= page.TotalRowCount)
            {
                return rows;
            }
        }
    }
}
