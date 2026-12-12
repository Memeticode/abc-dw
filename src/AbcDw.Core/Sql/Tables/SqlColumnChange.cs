namespace AbcDw;

/// <summary>
/// A change to one column of an existing table, as part of an <see cref="AlterTableCommand"/>:
/// the column as it is to be from now on.
/// </summary>
/// <param name="Column">The column to change, by the name it has now.</param>
/// <param name="To">
/// What the column becomes. All of it counts, not only what differs from the column as it is:
/// another <see cref="SqlColumn.Name"/> renames the column, a size that is left out means
/// what it means when a table is created, and a <see cref="SqlColumn.Comment"/> that is left
/// out takes the column's comment away. For an identity column, a seed and an increment
/// that are left out stay as they are.
/// </param>
/// <remarks>
/// <para>
/// <see cref="SqlColumnChangeRules"/> lists what about a column can change, and which uses of
/// the column stop a change.
/// </para>
/// <para>
/// A change never alters a value on its own account. When the column is to stop allowing
/// null, the command fails while a row holds no value in it. When a row holds a value that
/// conflicts with the change, the command fails too, unless
/// <see cref="ClearConflictingValues"/> says otherwise. A value conflicts with a change when
/// the column could not hold it afterwards: text longer than the new max length, or a number
/// that the new kind, precision, or scale has no room for.
/// <see cref="GetColumnChangeConflictsQuery"/> counts such values without changing anything.
/// </para>
/// </remarks>
public sealed record SqlColumnChange(SqlColumnName Column, SqlColumn To)
{
    /// <summary>
    /// True to set each value that conflicts with the change to null, instead of failing. The
    /// column must allow null after the change.
    /// </summary>
    /// <remarks>
    /// The values are cleared by an ordinary update of the table, just before the column is
    /// changed and as part of the same command. The table's triggers run for it.
    /// </remarks>
    public bool ClearConflictingValues { get; init; }
}
