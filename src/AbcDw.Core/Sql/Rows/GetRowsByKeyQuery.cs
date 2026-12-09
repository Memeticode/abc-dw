namespace AbcDw;

/// <summary>Reads the rows of a table whose key is one of the keys given.</summary>
/// <param name="Table">The table to read. It must have a key.</param>
/// <param name="Keys">
/// The keys to look for, from 1 to <see cref="MaxKeys"/>. Each key has one value for each key
/// column of the table, in key order, as <see cref="SqlFilter"/> takes a value. A key that no
/// row has is passed over, and a key given twice finds its row once.
/// </param>
/// <remarks>
/// <para>
/// The answer holds the rows that were found, in no order that can be counted on, and their
/// number as its total. It is how to learn which of many rows a table already holds, and what
/// they hold, without reading the whole table.
/// </para>
/// <para>
/// Whether two keys of text are the same is for the database to say, as it is for the table's
/// key: one that is set up to ignore capitals finds a row whose key differs from the key given
/// only in them, and the answer holds the key as the row has it.
/// </para>
/// <para>
/// The query fails with <see cref="ArgumentException"/> when it breaks one of
/// <see cref="SqlRowRules"/>, and with <see cref="InvalidOperationException"/> when the table
/// does not exist. Run through an <see cref="ISqlBatch"/>, it sees the rows as the batch has
/// left them.
/// </para>
/// </remarks>
public sealed record GetRowsByKeyQuery(SqlObjectName Table, IReadOnlyList<IReadOnlyList<object?>> Keys)
    : ISqlQuery<SqlRowSet>
{
    /// <summary>The most keys one query or command can name.</summary>
    public const int MaxKeys = 1000;

    /// <summary>The columns to return, in order. Empty returns every column in table order.</summary>
    public IReadOnlyList<SqlColumnName> Columns { get; init; } = [];
}
