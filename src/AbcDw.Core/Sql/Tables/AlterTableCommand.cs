namespace AbcDw;

/// <summary>
/// Adds columns to an existing table, drops columns from it, changes columns it has, or any
/// mix of these. All the changes are applied together: if any of them fails, the table is left
/// as it was.
/// </summary>
/// <param name="Table">The table to change.</param>
/// <remarks>
/// <para>
/// The command fails with <see cref="InvalidOperationException"/> when the table does not exist,
/// a column to add is already there, or a column to drop or to change is missing. It also
/// fails when a column to drop is part of the table's key, one of its indexes, or one of its
/// foreign keys, or is read by a view. Drop the index, foreign key, or view first. Use
/// <see cref="SqlColumnDiff"/> to work out which columns to add and drop.
/// </para>
/// <para>
/// Columns are dropped first, then columns are changed, then columns are added. So a column
/// can take the name of one that is dropped by the same command, but not the name of one that
/// is renamed by it.
/// </para>
/// </remarks>
public sealed record AlterTableCommand(SqlObjectName Table) : ISqlCommand
{
    /// <summary>
    /// Columns to add, in order, after the table's existing columns. An added column always
    /// allows null, whatever its <see cref="SqlColumn.IsNullable"/> says, because the rows
    /// already in the table have no value for it. It is given the comment it has.
    /// </summary>
    public IReadOnlyList<SqlColumn> AddColumns { get; init; } = [];

    /// <summary>Columns to drop, along with the data they hold.</summary>
    public IReadOnlyList<SqlColumnName> DropColumns { get; init; } = [];

    /// <summary>
    /// Columns to change: to rename, to give another kind or size, to make allow null or stop
    /// allowing it, or to give another comment or none. A column keeps its place in the table
    /// and the values it holds.
    /// </summary>
    /// <remarks>
    /// <see cref="SqlColumnChangeRules"/> lists what can change. The command fails with
    /// <see cref="InvalidOperationException"/> when a change is not allowed, and when the rows
    /// of the table hold values that the changed column could not hold, as
    /// <see cref="SqlColumnChange"/> describes. A change that asks for what the column
    /// already is does nothing.
    /// </remarks>
    public IReadOnlyList<SqlColumnChange> ChangeColumns { get; init; } = [];
}
