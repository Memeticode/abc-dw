namespace AbcDw;

/// <summary>
/// Counts, for each change to a column of a table, the rows that hold a value that conflicts
/// with the change: one the column could not hold afterwards. Nothing is changed.
/// </summary>
/// <param name="Table">The table whose columns would be changed.</param>
/// <param name="Changes">The changes, as they would be given to an <see cref="AlterTableCommand"/>.</param>
/// <remarks>
/// <para>
/// The answer has one entry for each change that some row conflicts with, in the order of
/// <paramref name="Changes"/>. It is empty when every value would be kept. A row that holds
/// null in a column conflicts with nothing: whether a column can stop allowing null is not
/// part of the answer.
/// </para>
/// <para>
/// The query fails with <see cref="InvalidOperationException"/> when the table does not exist,
/// it has no column of a change's name, or a change asks for a kind the column cannot become.
/// </para>
/// </remarks>
public sealed record GetColumnChangeConflictsQuery(SqlObjectName Table, IReadOnlyList<SqlColumnChange> Changes)
    : ISqlQuery<IReadOnlyList<SqlColumnChangeConflict>>;

/// <summary>The rows of a table that stand in the way of a change to one of its columns.</summary>
/// <param name="Change">The change.</param>
/// <param name="RowCount">How many rows hold a value in the column that it could not hold after the change.</param>
public sealed record SqlColumnChangeConflict(SqlColumnChange Change, long RowCount);
