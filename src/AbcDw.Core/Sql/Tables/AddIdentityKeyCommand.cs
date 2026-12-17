namespace AbcDw;

/// <summary>
/// Gives an existing table an identity column and makes that column the table's key, in place
/// of the key it has. The columns that were the key stay unique, and still never hold null.
/// </summary>
/// <param name="Table">The table. It has a key.</param>
/// <param name="Column">
/// The identity column to add, after the columns the table has. It is an identity column, as
/// <see cref="SqlColumn.IsIdentity"/> describes, of a name the table does not have yet.
/// </param>
/// <param name="UniqueColumns">
/// The columns that are the table's key now, in key order. They are given so that what the
/// command does can be said without the database, and it is refused when they are not the key.
/// </param>
/// <remarks>
/// <para>
/// Every row the table holds is given a number, in an order the database chooses. Nothing
/// else about the rows changes. The key the table had becomes a unique constraint, which the
/// database names.
/// </para>
/// <para>
/// The command fails with <see cref="InvalidOperationException"/> when the table does not
/// exist, has no key or another key than the columns that were given, has an identity column
/// already or a column of the new one's name, and when the database refuses, as it does while
/// a foreign key refers to the key. In a batch, everything is undone then.
/// </para>
/// </remarks>
public sealed record AddIdentityKeyCommand(
    SqlObjectName Table, SqlColumn Column, IReadOnlyList<SqlColumnName> UniqueColumns) : ISqlCommand;
