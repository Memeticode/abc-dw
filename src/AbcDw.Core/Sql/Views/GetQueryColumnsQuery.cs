namespace AbcDw;

/// <summary>
/// Reports the columns a SELECT statement would return, without running it for its rows.
/// </summary>
/// <param name="Sql">A single SELECT statement in the database engine's own SQL dialect.</param>
/// <remarks>
/// <para>
/// Use this to learn the columns a view will have before the view is created or replaced, for
/// example to work out with <see cref="SqlColumnDiff"/> how its output table has to change.
/// </para>
/// <para>
/// A text column comes with its <see cref="SqlColumn.MaxLength"/> and a decimal column with
/// its <see cref="SqlColumn.Precision"/> and <see cref="SqlColumn.Scale"/> where the engine
/// knows them and they are sizes a column of a table can have. An engine knows the size of a
/// column that is passed on as it is; of a computed column, one engine works it out and
/// another does not. A column is reported as allowing null when the engine cannot tell.
/// </para>
/// <para>
/// The query fails with <see cref="InvalidOperationException"/> when the statement is not
/// valid, is more than one statement, or returns a column that has no name, a name the model
/// cannot use, or the name of another column. It fails with
/// <see cref="NotSupportedException"/> when a column's type has no data kind.
/// </para>
/// </remarks>
public sealed record GetQueryColumnsQuery(string Sql) : ISqlQuery<IReadOnlyList<SqlColumn>>;
