namespace AbcDw;

/// <summary>
/// Holds the rows of an existing table to being unique in some of its columns: no two rows
/// may hold the same values in them. Null counts as a value, so two rows that both hold null
/// in every one of the columns are the same there.
/// </summary>
/// <param name="Table">The table.</param>
/// <param name="Name">
/// The name of the constraint, which is unique among the constraints, tables, and indexes of
/// the table's schema.
/// </param>
/// <param name="Columns">
/// The columns, in order. At least one. A column holds what a column of an index's key can
/// hold, as <see cref="SqlIndex.KeyColumns"/> describes: no JSON, and text of at most
/// <see cref="SqlColumnRules.MaxIndexedLength"/> characters.
/// </param>
/// <remarks>
/// <para>
/// Unlike a unique index, which <see cref="CreateIndexCommand"/> makes, the constraint is
/// judged when a statement ends and not row by row. So a statement that takes a value from one
/// row and gives it to another, or deletes the row that held it and adds one that holds it,
/// passes when no two rows hold the same values once it is done. The columns have no order of
/// their own: a constraint keeps rows apart and is not for sorting by.
/// </para>
/// <para>
/// The command fails with <see cref="InvalidOperationException"/> when the table does not
/// exist, the name is taken, or rows of the table already hold the same values in the columns.
/// </para>
/// </remarks>
public sealed record CreateUniqueConstraintCommand(
    SqlObjectName Table, string Name, IReadOnlyList<SqlColumnName> Columns) : ISqlCommand;

/// <summary>
/// Takes a unique constraint away from a table. Rows can then hold the same values in what it
/// kept unique. Nothing happens when the table has no constraint of that name.
/// </summary>
/// <param name="Table">The table.</param>
/// <param name="Name">The name of the constraint.</param>
public sealed record DropUniqueConstraintCommand(SqlObjectName Table, string Name) : ISqlCommand;
