namespace AbcDw;

/// <summary>Removes the rows of a table whose key is one of the keys given.</summary>
/// <param name="Table">The table to remove rows from. It must have a key.</param>
/// <param name="Keys">
/// The keys of the rows to remove, from 1 to <see cref="GetRowsByKeyQuery.MaxKeys"/>, as
/// <see cref="GetRowsByKeyQuery"/> takes them. A key that no row has is passed over.
/// </param>
/// <remarks>
/// <para>
/// Either every row that is found is removed or, when the database refuses one, for example
/// because a foreign key still refers to it, none is. Whether two keys of text are the same
/// is for the database to say, as it is for <see cref="GetRowsByKeyQuery"/>.
/// </para>
/// <para>
/// The command fails with <see cref="ArgumentException"/> when it breaks one of
/// <see cref="SqlRowRules"/>, and with <see cref="InvalidOperationException"/> when the table
/// does not exist.
/// </para>
/// </remarks>
public sealed record DeleteRowsByKeyCommand(SqlObjectName Table, IReadOnlyList<IReadOnlyList<object?>> Keys)
    : ISqlCommand;
