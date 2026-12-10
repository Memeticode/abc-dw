namespace AbcDw;

/// <summary>Adds an index to an existing table.</summary>
/// <param name="Table">The table to index.</param>
/// <param name="Index">The index to create.</param>
/// <remarks>
/// <para>
/// The index must follow <see cref="SqlIndexRules"/>. The command fails with
/// <see cref="InvalidOperationException"/> when the table does not exist, or when an
/// index of any table in the schema, or a table or view in the schema, already has the index's
/// name. A unique index fails with the same exception, and nothing is changed, when rows
/// already in the table repeat its key.
/// </para>
/// <para>
/// A text column that the index is ordered by cannot have a max length over
/// <see cref="SqlColumnRules.MaxIndexedLength"/>. On SQL Server, which cannot index a column
/// of unbounded size, a text or binary column that has no size yet is given one: 450
/// characters or 900 bytes. That fails, and nothing is changed, when the column already holds
/// a longer value. On PostgreSQL such a column stays as it is.
/// </para>
/// </remarks>
public sealed record CreateIndexCommand(SqlObjectName Table, SqlIndex Index) : ISqlCommand;
