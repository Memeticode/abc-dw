namespace AbcDw;

/// <summary>A column that exists on both sides of a comparison but holds a different kind of value.</summary>
/// <param name="Name">The column's name.</param>
/// <param name="CurrentKind">The kind of value the column holds now.</param>
/// <param name="DesiredKind">The kind of value the column should hold.</param>
public sealed record SqlColumnKindChange(SqlColumnName Name, SqlDataKind CurrentKind, SqlDataKind DesiredKind);

/// <summary>
/// The differences between the columns something has and the columns it should have, for example
/// between a table and the view it is loaded from.
/// </summary>
/// <remarks>
/// Columns are matched by name, using ordinal, case-sensitive comparison. Column order and
/// whether a column allows null are not compared: a view does not report nullability reliably,
/// and a column added to a table always goes last.
/// </remarks>
public sealed class SqlColumnDiff
{
    private SqlColumnDiff(
        IReadOnlyList<SqlColumn> added,
        IReadOnlyList<SqlColumn> removed,
        IReadOnlyList<SqlColumnKindChange> changed)
    {
        Added = added;
        Removed = removed;
        Changed = changed;
    }

    /// <summary>Columns that are desired but not there yet, in the desired order.</summary>
    public IReadOnlyList<SqlColumn> Added { get; }

    /// <summary>Columns that are there now but no longer desired, in their current order.</summary>
    public IReadOnlyList<SqlColumn> Removed { get; }

    /// <summary>
    /// Columns on both sides whose data kind differs. <see cref="AlterTableCommand"/> can
    /// change a column's kind only in the few ways <see cref="SqlColumnChangeRules.KindsFrom"/>
    /// lists, so the caller decides what to do about these.
    /// </summary>
    public IReadOnlyList<SqlColumnKindChange> Changed { get; }

    /// <summary>True when the two sets of columns have the same names and data kinds.</summary>
    public bool IsEmpty => Added.Count == 0 && Removed.Count == 0 && Changed.Count == 0;

    /// <summary>Compares the columns something has now with the columns it should have.</summary>
    /// <param name="current">The columns that exist now, for example a table's.</param>
    /// <param name="desired">The columns that should exist, for example a view's.</param>
    public static SqlColumnDiff Between(IReadOnlyList<SqlColumn> current, IReadOnlyList<SqlColumn> desired)
    {
        var currentByName = current.ToDictionary(column => column.Name);
        var desiredNames = desired.Select(column => column.Name).ToHashSet();

        var added = new List<SqlColumn>();
        var changed = new List<SqlColumnKindChange>();
        foreach (var column in desired)
        {
            if (!currentByName.TryGetValue(column.Name, out var existing))
            {
                added.Add(column);
            }
            else if (existing.DataKind != column.DataKind)
            {
                changed.Add(new SqlColumnKindChange(column.Name, existing.DataKind, column.DataKind));
            }
        }

        var removed = current.Where(column => !desiredNames.Contains(column.Name)).ToList();
        return new SqlColumnDiff(added, removed, changed);
    }
}
