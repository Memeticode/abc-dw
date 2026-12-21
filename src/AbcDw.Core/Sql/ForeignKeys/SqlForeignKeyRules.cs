namespace AbcDw;

/// <summary>
/// The rules every database engine applies to a table's foreign keys, so a table is accepted
/// or rejected the same way whichever engine creates it.
/// </summary>
public static class SqlForeignKeyRules
{
    /// <summary>The most columns one foreign key can have.</summary>
    public const int MaxColumns = 16;

    /// <summary>
    /// Checks the parts of the table's foreign keys that can be judged without looking at the
    /// tables they refer to.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// Two foreign keys share a name, a foreign key is named like its table, or a foreign key
    /// has no columns, more than <see cref="MaxColumns"/> columns, a different number of
    /// referenced columns, a column listed twice, a column the table does not have, a JSON
    /// column, or a cascading delete from the table to itself.
    /// </exception>
    public static void Check(SqlTable table)
    {
        var owner = Label(table.Name);
        var columns = table.Columns.ToDictionary(column => column.Name);
        var names = new HashSet<string>(StringComparer.Ordinal);

        foreach (var foreignKey in table.ForeignKeys)
        {
            var label = $"Foreign key '{foreignKey.Name}' on {owner}";
            if (!names.Add(foreignKey.Name))
            {
                throw new ArgumentException(
                    $"Table {owner} has more than one foreign key named '{foreignKey.Name}'.");
            }

            if (foreignKey.Name == table.Name.Name)
            {
                throw new ArgumentException($"{label} cannot have the same name as its table.");
            }

            if (foreignKey.Columns.Count == 0)
            {
                throw new ArgumentException($"{label} needs at least one column.");
            }

            if (!Enum.IsDefined(foreignKey.OnDelete))
            {
                throw new ArgumentException($"{label} has an unknown delete action '{foreignKey.OnDelete}'.");
            }

            if (foreignKey.OnDelete is SqlForeignKeyAction.Cascade && foreignKey.ReferencedTable == table.Name)
            {
                throw new ArgumentException(
                    $"{label} refers to its own table, so it cannot cascade deletes. " +
                    "SQL Server does not allow a table to cascade from itself.");
            }

            if (foreignKey.Columns.Count > MaxColumns)
            {
                throw new ArgumentException(
                    $"{label} has {foreignKey.Columns.Count} columns. A foreign key can have at most {MaxColumns}.");
            }

            if (foreignKey.ReferencedColumns.Count != foreignKey.Columns.Count)
            {
                throw new ArgumentException(
                    $"{label} has {foreignKey.Columns.Count} columns but refers to " +
                    $"{foreignKey.ReferencedColumns.Count} columns of {Label(foreignKey.ReferencedTable)}. " +
                    "The two counts must be the same.");
            }

            var used = new HashSet<SqlColumnName>();
            foreach (var name in foreignKey.Columns)
            {
                if (!columns.TryGetValue(name, out var column))
                {
                    throw new ArgumentException($"{label} uses column '{name.Name}', which the table does not have.");
                }

                if (!used.Add(name))
                {
                    throw new ArgumentException($"{label} lists column '{name.Name}' more than once.");
                }

                if (column.DataKind is SqlDataKind.JSON || SqlShapeText.IsShape(column.DataKind))
                {
                    throw new ArgumentException(
                        $"{label} cannot use column '{name.Name}' because it holds {column.DataKind} values.");
                }
            }

            var referenced = new HashSet<SqlColumnName>();
            foreach (var name in foreignKey.ReferencedColumns)
            {
                if (!referenced.Add(name))
                {
                    throw new ArgumentException($"{label} lists referenced column '{name.Name}' more than once.");
                }
            }
        }
    }

    /// <summary>
    /// Checks one foreign key against the table it refers to. Call <see cref="Check"/> first.
    /// </summary>
    /// <param name="table">The table the foreign key is on.</param>
    /// <param name="foreignKey">One of the table's foreign keys.</param>
    /// <param name="referenced">The table the foreign key refers to, as it is or will be in the database.</param>
    /// <exception cref="ArgumentException">
    /// The referenced table does not have one of the referenced columns, or a column holds a
    /// different kind of value from the column it refers to, text with another max length, or
    /// decimal numbers with another precision or scale.
    /// </exception>
    /// <remarks>
    /// <para>
    /// Whether the referenced columns are a key or the key of a unique index is left to the
    /// database, which rejects the foreign key when they are not.
    /// </para>
    /// <para>
    /// SQL Server wants a column of a foreign key to be the same size as the column it refers
    /// to. PostgreSQL does not, so the rule is applied here to keep the engines the same. A
    /// text column that has no max length yet does not break it: it is given the max length
    /// it needs when the foreign key is created.
    /// </para>
    /// </remarks>
    public static void CheckReference(SqlTable table, SqlForeignKey foreignKey, SqlTable referenced)
    {
        var label = $"Foreign key '{foreignKey.Name}' on {Label(table.Name)}";
        var columns = table.Columns.ToDictionary(column => column.Name);
        var referencedColumns = referenced.Columns.ToDictionary(column => column.Name);

        for (var i = 0; i < foreignKey.Columns.Count; i++)
        {
            var column = columns[foreignKey.Columns[i]];
            var name = foreignKey.ReferencedColumns[i];
            if (!referencedColumns.TryGetValue(name, out var target))
            {
                throw new ArgumentException(
                    $"{label} refers to column '{name.Name}', which {Label(referenced.Name)} does not have.");
            }

            if (column.DataKind != target.DataKind)
            {
                throw new ArgumentException(
                    $"{label} matches column '{column.Name.Name}', which holds {column.DataKind} values, with " +
                    $"'{name.Name}' of {Label(referenced.Name)}, which holds {target.DataKind} values. " +
                    "Both must hold the same kind of value.");
            }

            // The column a foreign key refers to is part of a key or of a unique index, so
            // when it holds text it holds at most so many characters.
            var targetLength = target.MaxLength ?? SqlColumnRules.MaxIndexedLength;
            if (column.DataKind is SqlDataKind.String && column.MaxLength is { } length && length != targetLength)
            {
                throw new ArgumentException(
                    $"{label} matches column '{column.Name.Name}', which holds at most {length} characters, with " +
                    $"'{name.Name}' of {Label(referenced.Name)}, which holds at most {targetLength}. " +
                    "Both must hold text of the same length.");
            }

            if (column.DataKind is SqlDataKind.Decimal && Digits(column) != Digits(target))
            {
                throw new ArgumentException(
                    $"{label} matches column '{column.Name.Name}', which holds numbers with " +
                    $"{DescribeDigits(column)}, with '{name.Name}' of {Label(referenced.Name)}, which holds numbers " +
                    $"with {DescribeDigits(target)}. Both must have the same precision and scale.");
            }
        }
    }

    /// <summary>The precision and scale of a decimal column, which are the default ones when it has none.</summary>
    private static (int Precision, int Scale) Digits(SqlColumn column) =>
        (column.Precision ?? SqlColumnRules.DefaultPrecision, column.Scale ?? SqlColumnRules.DefaultScale);

    private static string DescribeDigits(SqlColumn column) =>
        $"{Digits(column).Precision} digits, {Digits(column).Scale} of them after the decimal point";

    /// <summary>
    /// Checks that deleting a row can reach the table along one chain of cascading foreign keys
    /// only. Call <see cref="Check"/> first.
    /// </summary>
    /// <param name="table">The table to check, which may not exist yet.</param>
    /// <param name="getTable">
    /// Reads a table from the database, with its foreign keys. The answer is null when the
    /// table does not exist; the chain is not followed past such a table.
    /// </param>
    /// <exception cref="ArgumentException">
    /// Two cascading foreign keys of the table lead to the same table, directly or through
    /// the cascading foreign keys of the tables they refer to.
    /// </exception>
    /// <remarks>
    /// SQL Server refuses such a table. PostgreSQL would accept it, so the rule is applied
    /// here to keep the engines the same.
    /// </remarks>
    public static async Task CheckCascadePathsAsync(SqlTable table, Func<SqlObjectName, Task<SqlTable?>> getTable)
    {
        // For each table a delete could cascade from, the foreign key of this table it would arrive through.
        var arrivesThrough = new Dictionary<SqlObjectName, SqlForeignKey>();

        foreach (var foreignKey in table.ForeignKeys.Where(Cascades))
        {
            var visited = new HashSet<SqlObjectName> { foreignKey.ReferencedTable };
            var pending = new Queue<SqlObjectName>(visited);
            while (pending.TryDequeue(out var name))
            {
                if (arrivesThrough.TryGetValue(name, out var other))
                {
                    throw new ArgumentException(
                        $"Foreign keys '{other.Name}' and '{foreignKey.Name}' on {Label(table.Name)} would both " +
                        $"cascade deletes from {Label(name)}. A delete may reach a table along one chain of " +
                        "cascading foreign keys only.");
                }

                arrivesThrough.Add(name, foreignKey);

                // The table being checked is not followed: it cannot cascade from itself.
                var ancestor = name == table.Name ? null : await getTable(name);
                foreach (var next in ancestor?.ForeignKeys.Where(Cascades) ?? [])
                {
                    if (visited.Add(next.ReferencedTable))
                    {
                        pending.Enqueue(next.ReferencedTable);
                    }
                }
            }
        }

        static bool Cascades(SqlForeignKey foreignKey) => foreignKey.OnDelete is SqlForeignKeyAction.Cascade;
    }

    private static string Label(SqlObjectName name) => $"{name.Schema}.{name.Name}";
}
