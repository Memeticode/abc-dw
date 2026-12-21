namespace AbcDw;

/// <summary>
/// The rules every database engine applies to a table's indexes, so a table is accepted or
/// rejected the same way whichever engine creates it.
/// </summary>
public static class SqlIndexRules
{
    /// <summary>The most columns one index can have, counting key and included columns together.</summary>
    public const int MaxColumns = 32;

    /// <summary>Checks that every index of the table can be created on any engine.</summary>
    /// <exception cref="ArgumentException">
    /// Two indexes share a name, an index is named like its table, or an index has no key
    /// columns, more than <see cref="MaxColumns"/> columns, a column listed twice, a column the
    /// table does not have, or a JSON key column.
    /// </exception>
    public static void Check(SqlTable table)
    {
        var owner = $"{table.Name.Schema}.{table.Name.Name}";
        var columns = table.Columns.ToDictionary(column => column.Name);
        var names = new HashSet<string>(StringComparer.Ordinal);

        foreach (var index in table.Indexes)
        {
            var label = $"Index '{index.Name}' on {owner}";
            if (!names.Add(index.Name))
            {
                throw new ArgumentException($"Table {owner} has more than one index named '{index.Name}'.");
            }

            if (index.Name == table.Name.Name)
            {
                throw new ArgumentException($"{label} cannot have the same name as its table.");
            }

            if (index.KeyColumns.Count == 0)
            {
                throw new ArgumentException($"{label} needs at least one key column.");
            }

            var total = index.KeyColumns.Count + index.IncludedColumns.Count;
            if (total > MaxColumns)
            {
                throw new ArgumentException(
                    $"{label} has {total} columns. An index can have at most {MaxColumns}, " +
                    "counting key and included columns together.");
            }

            var used = new HashSet<SqlColumnName>();
            foreach (var name in index.KeyColumns.Select(key => key.Column).Concat(index.IncludedColumns))
            {
                if (!columns.ContainsKey(name))
                {
                    throw new ArgumentException($"{label} uses column '{name.Name}', which the table does not have.");
                }

                if (!used.Add(name))
                {
                    throw new ArgumentException($"{label} lists column '{name.Name}' more than once.");
                }
            }

            foreach (var key in index.KeyColumns)
            {
                var kind = columns[key.Column].DataKind;
                if (kind is SqlDataKind.JSON || SqlShapeText.IsShape(kind))
                {
                    throw new ArgumentException(
                        $"{label} cannot be ordered by column '{key.Column.Name}' because it holds {kind} values.");
                }
            }
        }
    }
}
