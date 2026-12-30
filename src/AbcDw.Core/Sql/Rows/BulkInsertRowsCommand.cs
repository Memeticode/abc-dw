namespace AbcDw;

/// <summary>
/// Adds rows to a table as they arrive, however many there are, by the way the engine has for
/// taking many rows at once. Either every row is added or, when one is refused, none is.
/// </summary>
/// <param name="Table">The table to add rows to.</param>
/// <param name="Columns">
/// The columns that values are given for. Every column that does not allow null must be
/// named. A column left out holds null in the new rows.
/// </param>
/// <param name="Rows">
/// The rows to add, in the order they arrive. There may be none. Each row has one value per
/// named column, in the same order, as the .NET type listed for the column's data kind on
/// <see cref="SqlRowSet"/>, or null. They are read once, a row at a time as the database takes
/// them, and are never all held at once.
/// </param>
/// <remarks>
/// <para>
/// The rows are held to what <see cref="InsertRowsCommand"/> holds its rows to, and nothing
/// else differs for the table: its triggers run, and its key, unique indexes, foreign keys,
/// and checks are kept. The command fails with <see cref="ArgumentException"/> when it breaks
/// one of <see cref="SqlRowRules"/>, which for a row is found when the row is read and says
/// which row it was, counted from 1, and with <see cref="InvalidOperationException"/> when the
/// table does not exist. What reading the rows itself fails with is passed on as it is.
/// </para>
/// <para>
/// The database takes the rows as one statement. Outside a batch that statement is given the
/// usual half a minute, so rows of unknown number belong in a batch that says how long a
/// statement may take.
/// </para>
/// <para>
/// Since the rows are read once, the command can be run once. Previewing a batch that holds
/// it reads them, and says what would be refused without keeping a row.
/// </para>
/// </remarks>
public sealed record BulkInsertRowsCommand(
    SqlObjectName Table,
    IReadOnlyList<SqlColumnName> Columns,
    IAsyncEnumerable<IReadOnlyList<object?>> Rows) : ISqlCommand;
