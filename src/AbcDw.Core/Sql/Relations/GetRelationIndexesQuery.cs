namespace AbcDw;

/// <summary>
/// Reads the indexes of anything rows can be read from, as the database has them, in order of
/// their names. The answer is null when there is no such relation, and empty when it has none.
/// </summary>
/// <remarks>
/// <para>
/// The indexes are described and not modelled. Every index the database keeps up is among
/// them, also the ones <see cref="SqlIndex"/> cannot describe: the index of a key, one that
/// holds only some of the rows, one on an expression, and one of any kind the engine has. An
/// index the database does not keep up, because building it failed or it was switched off, is
/// left out.
/// </para>
/// <para>
/// The query fails with <see cref="ArgumentException"/> for a relation whose schema or name
/// the model cannot write, which <see cref="GetRelationsQuery"/> does not list either.
/// </para>
/// </remarks>
public sealed record GetRelationIndexesQuery(SqlObjectName Relation) : ISqlQuery<IReadOnlyList<SqlRelationIndex>?>;

/// <summary>An index of a relation, as the database that holds the relation has it.</summary>
/// <param name="Name">The index's name.</param>
/// <param name="Method">
/// How the index is built, in the engine's own word in lower case: <c>btree</c>, <c>hash</c>,
/// <c>gin</c>, and so on for PostgreSQL, and <c>clustered</c>, <c>nonclustered</c>,
/// <c>clustered columnstore</c>, and so on for SQL Server.
/// </param>
/// <param name="IsUnique">Whether no two rows may hold the same values in what the index is ordered by.</param>
/// <param name="KeyColumns">
/// What the index is ordered by, most significant first. Empty for an index that has no order,
/// such as a columnstore index.
/// </param>
/// <param name="IncludedColumns">The columns kept in the index without being part of its order.</param>
/// <param name="Filter">
/// The condition a row meets to be in the index, in the engine's own SQL, or null when every
/// row is in it. SQL Server shows the condition only to a login that may see definitions: for
/// any other, this says that there is one the login may not see.
/// </param>
/// <param name="Constraint">
/// The name of the constraint the index is there to enforce, such as the primary key, or null
/// when it enforces none.
/// </param>
public sealed record SqlRelationIndex(
    string Name,
    string Method,
    bool IsUnique,
    IReadOnlyList<SqlRelationIndexColumn> KeyColumns,
    IReadOnlyList<string> IncludedColumns,
    string? Filter,
    string? Constraint);

/// <summary>One of the things an index is ordered by.</summary>
/// <param name="Expression">The name of a column, or the expression the index is on, in the engine's own SQL.</param>
/// <param name="IsDescending">Whether the index runs from the largest value to the smallest.</param>
public sealed record SqlRelationIndexColumn(string Expression, bool IsDescending);
