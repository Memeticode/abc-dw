namespace AbcDw;

/// <summary>
/// Lists everything in the database that rows can be read from: its tables and views, and
/// what else the engine has of the kind, as <see cref="SqlRelationKind"/> lists.
/// </summary>
/// <remarks>
/// The answer is in order of schema, then name, and leaves out the engine's own schemas. A
/// relation whose schema or name has characters that <see cref="SqlIdentifier"/> does not
/// allow is left out as well, because no command or query could name it.
/// </remarks>
public sealed record GetRelationsQuery : ISqlQuery<IReadOnlyList<SqlRelation>>;
