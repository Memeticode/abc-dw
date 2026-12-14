namespace AbcDw;

/// <summary>
/// The rules every database engine applies to a <see cref="SqlColumnChange"/>: what about an
/// existing column can change, and which uses of the column stop a change. They make a change
/// accepted or refused the same way whichever engine makes it.
/// </summary>
/// <remarks>
/// <para>A column can change:</para>
/// <list type="bullet">
/// <item>its name, to one that no other column of the table has;</item>
/// <item>whether it allows null, which a key column and an identity column never do;</item>
/// <item>
/// its size: its <see cref="SqlColumn.MaxLength"/>, or its <see cref="SqlColumn.Precision"/>
/// and <see cref="SqlColumn.Scale"/>;
/// </item>
/// <item>its kind, to one of those <see cref="KindsFrom"/> lists;</item>
/// <item>its <see cref="SqlColumn.Comment"/>, which nothing a column is used for stops.</item>
/// </list>
/// <para>
/// What a column is used for limits this, because that is where the engines disagree on what
/// they allow:
/// </para>
/// <list type="bullet">
/// <item>A column that a view reads can only change whether it allows null.</item>
/// <item>A column of a foreign key, on either side, cannot change its kind or its size.</item>
/// <item>A column that a check reads can only change whether it allows null.</item>
/// <item>
/// A column of the table's key or of an index can only be renamed and, when it holds text,
/// given a larger max length.
/// </item>
/// <item>An identity column can only be renamed.</item>
/// <item>A column whose comment is all that changes is never stopped.</item>
/// </list>
/// <para>
/// A trigger, procedure, or function that names a column is not looked at. One that names a
/// renamed column fails when it next runs.
/// </para>
/// </remarks>
public static class SqlColumnChangeRules
{
    /// <summary>
    /// The kinds a column of a kind can become. They are the ones every engine converts to in
    /// the same way, keeping every value as it is.
    /// </summary>
    /// <remarks>
    /// A column of whole numbers can become one of whole numbers of another size, of decimal
    /// numbers, or of text, which then holds each number as it is written. A
    /// <see cref="SqlDataKind.Float32"/> column can become <see cref="SqlDataKind.Float64"/>,
    /// and a <see cref="SqlDataKind.Date"/> column <see cref="SqlDataKind.DateTime"/>, with
    /// each date at midnight. Any other change of kind would read back differently from one
    /// engine to the next.
    /// </remarks>
    public static IReadOnlyList<SqlDataKind> KindsFrom(SqlDataKind kind) => kind switch
    {
        SqlDataKind.Int16 => [SqlDataKind.Int32, SqlDataKind.Int64, SqlDataKind.Decimal, SqlDataKind.String],
        SqlDataKind.Int32 => [SqlDataKind.Int16, SqlDataKind.Int64, SqlDataKind.Decimal, SqlDataKind.String],
        SqlDataKind.Int64 => [SqlDataKind.Int16, SqlDataKind.Int32, SqlDataKind.Decimal, SqlDataKind.String],
        SqlDataKind.Float32 => [SqlDataKind.Float64],
        SqlDataKind.Date => [SqlDataKind.DateTime],
        _ => [],
    };

    /// <summary>Whether a column, changed to what a change asks for, has another kind or size than it has now.</summary>
    /// <param name="current">The column as it is in the database.</param>
    /// <param name="to">The column as it is to be.</param>
    public static bool ChangesKindOrSize(SqlColumn current, SqlColumn to) =>
        to.DataKind != current.DataKind
        || to.MaxLength != current.MaxLength
        || (to.DataKind is SqlDataKind.Decimal
            && ((to.Precision ?? SqlColumnRules.DefaultPrecision) != current.Precision
                || (to.Scale ?? SqlColumnRules.DefaultScale) != current.Scale));

    /// <summary>
    /// Whether a column allows null after a change. A column of the table's key and an identity
    /// column never do, whatever the change says.
    /// </summary>
    public static bool AllowsNull(SqlTable table, SqlColumnChange change) =>
        change.To.IsNullable && !change.To.IsIdentity && !table.KeyColumns.Contains(change.Column);

    /// <summary>Checks that a column can become the kind a change asks for.</summary>
    /// <param name="table">The table the column is in.</param>
    /// <param name="current">The column as it is in the database.</param>
    /// <param name="to">The column as it is to be.</param>
    /// <exception cref="InvalidOperationException">
    /// The kind differs from the column's present kind and is not one <see cref="KindsFrom"/> lists for it.
    /// </exception>
    public static void CheckKind(SqlObjectName table, SqlColumn current, SqlColumn to)
    {
        var kinds = KindsFrom(current.DataKind);
        if (to.DataKind == current.DataKind || kinds.Contains(to.DataKind))
        {
            return;
        }

        throw new InvalidOperationException(
            $"Column '{current.Name.Name}' of {Label(table)} cannot change from {current.DataKind} to {to.DataKind}. " +
            (kinds.Count == 0
                ? $"A column of {current.DataKind} values cannot become another kind."
                : $"A column of {current.DataKind} values can become {OneOf(kinds)}."));
    }

    /// <summary>Checks one change against the table as it is.</summary>
    /// <param name="table">The table, with its columns, key, indexes, and foreign keys as they are in the database.</param>
    /// <param name="change">The change to one of the table's columns.</param>
    /// <param name="referencing">The foreign keys, of any table, that refer to the table.</param>
    /// <param name="readers">The views that read the column.</param>
    /// <exception cref="ArgumentException">
    /// What the column is to become breaks a rule that <see cref="SqlColumnRules.CheckColumn"/>
    /// checks, is longer than a text column of a key, of an index's key, or of a foreign key
    /// can be, or is to have its conflicting values cleared without allowing null.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The table has no such column, or the change is one that the column, or what the column
    /// is used for, does not allow.
    /// </exception>
    public static void Check(
        SqlTable table,
        SqlColumnChange change,
        IReadOnlyList<SqlForeignKeyReference> referencing,
        IReadOnlyList<SqlObjectName> readers)
    {
        var current = table.Columns.FirstOrDefault(column => column.Name == change.Column)
            ?? throw new InvalidOperationException(
                $"{Label(table.Name)} has no column named '{change.Column.Name}' to change.");
        var to = change.To;
        var label = $"Column '{change.Column.Name}' of {Label(table.Name)}";

        if (to.IsIdentity != current.IsIdentity)
        {
            throw new InvalidOperationException(current.IsIdentity
                ? $"{label} is an identity column and cannot stop being one."
                : $"{label} cannot become an identity column. An identity column can only be created with its table.");
        }

        SqlColumnRules.CheckColumn(table.Name, to);
        CheckKind(table.Name, current, to);

        var renames = to.Name != change.Column;
        var changesKindOrSize = ChangesKindOrSize(current, to);
        var allowsNull = AllowsNull(table, change);
        var changesNull = allowsNull != current.IsNullable;

        if (change.ClearConflictingValues && !allowsNull)
        {
            throw new ArgumentException(
                $"{label} cannot have its conflicting values cleared, because it is not to allow null.");
        }

        if (current.IsIdentity
            && (changesKindOrSize
                || (to.IdentitySeed ?? current.IdentitySeed) != current.IdentitySeed
                || (to.IdentityIncrement ?? current.IdentityIncrement) != current.IdentityIncrement))
        {
            throw new InvalidOperationException(
                $"{label} is an identity column, so it can only be renamed. " +
                "Its kind, seed, and increment stay as they are.");
        }

        if (readers.Count > 0 && (renames || changesKindOrSize))
        {
            var views = string.Join(", ", readers.Select(Label));
            throw new InvalidOperationException(
                $"{label} cannot {(renames ? "be renamed" : "change its kind or size")} because " +
                $"{(readers.Count == 1 ? $"view {views} reads" : $"views {views} read")} it.");
        }

        // One engine refuses to rename a column that a check reads, and the check is written
        // for the kind and size the column has.
        if ((renames || changesKindOrSize)
            && table.Checks.FirstOrDefault(check => check.Columns.Contains(change.Column)) is { } check)
        {
            throw new InvalidOperationException(
                $"{label} cannot {(renames ? "be renamed" : "change its kind or size")} because the check " +
                $"{check.Definition} reads it. Drop the check first.");
        }

        if (changesKindOrSize)
        {
            if (table.ForeignKeys.FirstOrDefault(foreignKey => foreignKey.Columns.Contains(change.Column)) is { } own)
            {
                // A foreign key is told by what it refers to, as an index is by its order.
                throw new InvalidOperationException(
                    $"{label} cannot change its kind or size because it is part of a foreign key that refers to " +
                    $"{Label(own.ReferencedTable)}.");
            }

            if (referencing.FirstOrDefault(reference => reference.ForeignKey.ReferencedColumns.Contains(change.Column))
                is { } other)
            {
                throw new InvalidOperationException(
                    $"{label} cannot change its kind or size because a foreign key of {Label(other.Table)} " +
                    "refers to it.");
            }
        }

        var isKey = table.KeyColumns.Contains(change.Column);
        var index = table.Indexes.FirstOrDefault(index =>
            index.KeyColumns.Any(key => key.Column == change.Column) || index.IncludedColumns.Contains(change.Column));
        if (isKey || index is not null)
        {
            // A comparison with a missing max length is false, so text of any length never counts as longer.
            var isLongerText = current.DataKind is SqlDataKind.String && to.DataKind is SqlDataKind.String
                && to.MaxLength > current.MaxLength;
            if (changesNull || (changesKindOrSize && !isLongerText))
            {
                throw new InvalidOperationException(
                    $"{label} is part of " +
                    (isKey ? "the table's key" : $"the index ordered by {SqlCommandDescriptions.OrderedBy(index!)}") +
                    ", so it can only be " +
                    (current.DataKind is SqlDataKind.String ? "renamed or given a larger max length." : "renamed."));
            }
        }

        if (SqlColumnRules.IndexedColumns(table).Contains(change.Column))
        {
            SqlColumnRules.CheckIndexedSize(table.Name, to);
        }
    }

    private static string OneOf(IReadOnlyList<SqlDataKind> kinds) => kinds.Count switch
    {
        1 => kinds[0].ToString(),
        2 => $"{kinds[0]} or {kinds[1]}",
        _ => $"{string.Join(", ", kinds.Take(kinds.Count - 1))}, or {kinds[^1]}",
    };

    private static string Label(SqlObjectName table) => $"{table.Schema}.{table.Name}";
}
